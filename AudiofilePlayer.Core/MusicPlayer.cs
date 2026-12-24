using System.Collections.Concurrent;

namespace AudiofilePlayer.Core;

public enum PlayerState { Stopped, Playing, Paused }

/// <summary>What a "delete the current folder" would remove; show this to the user before calling it.</summary>
/// <param name="FolderPath">The folder that would be deleted.</param>
/// <param name="FileCount">All files in it, including subfolders and files that are not tracks.</param>
/// <param name="TrackCount">How many of those are tracks in the playlist.</param>
/// <param name="TotalBytes">Total size of all files.</param>
public sealed record DirectoryDeletionPreview(string FolderPath, int FileCount, int TrackCount, long TotalBytes);

/// <summary>
/// The whole player behind one UI-free class: load a folder tree, play in order or shuffled (no repeats),
/// optional crossfade, volume, seeking, tag info, and deleting the current track or its folder.
///
/// Threading: create it and call it on the UI thread. Every event is raised on that thread
/// (the audio thread's "track ended" signal is marshalled through the SynchronizationContext captured at
/// construction), so UI code never needs Invoke/BeginInvoke.
/// </summary>
public sealed class MusicPlayer : IDisposable
{
    /// <summary>Crossfade length used for manual Next/Previous, capped so skipping stays snappy.</summary>
    private const double ManualFadeSeconds = 2.0;

    private const string NoSoundNotice = "No sound device found. Connect one and press Play";

    private readonly IAudioEngine _engine;
    private readonly IFileRemover _files;
    private readonly Playlist _playlist = new();
    private readonly SynchronizationContext _context;

    private PlayerState _state = PlayerState.Stopped;
    private string? _libraryRoot;
    private string? _playlistFile;
    private bool _playlistModified;
    private string? _infoPath;
    private TrackInfo? _info;
    private double _crossfadeSeconds, _pauseFadeSeconds;
    private int _volume = 80;
    private bool _advanceWhenResumed;   // the track ended while paused
    private bool _disposed;

    private ConcurrentDictionary<string, TrackSummary> _searchIndex = new();
    private CancellationTokenSource? _indexCancel;
    private bool _searchIndexReady = true;
    private readonly object _fileLock = new();   // the indexer must not hold a file open while it is being deleted

    public MusicPlayer() : this(new AudioEngine(), new FileRemover())
    {
    }

    /// <summary>For tests, which play without a sound card.</summary>
    internal MusicPlayer(IAudioEngine engine, IFileRemover files)
    {
        _engine = engine;
        _files = files;
        _context = SynchronizationContext.Current ?? new SynchronizationContext();
        _engine.TrackEnding += track => _context.Post(_ => OnTrackEnding(track), null);
        _engine.OutputFailed += error => _context.Post(_ => OnOutputFailed(error), null);
        _engine.PauseFaded += () => _context.Post(_ => OnPauseFaded(), null);
        ApplyVolume();
    }

    // ------------------------------------------------------------------ events

    /// <summary>State, play mode, track position or track count changed: refresh status displays.</summary>
    public event EventHandler? StateChanged;

    /// <summary>The current track (and so <see cref="CurrentPath"/>/<see cref="CurrentInfo"/>) changed.</summary>
    public event EventHandler? TrackChanged;

    /// <summary>
    /// A human-readable note about what just happened (a file was skipped, something was deleted).
    /// Always raised after the <see cref="TrackChanged"/> and <see cref="StateChanged"/> of the same operation.
    /// </summary>
    public event EventHandler<string>? Notice;

    /// <summary>All tags of the opened folder have been read: run a search again to get complete results.</summary>
    public event EventHandler? SearchIndexReady;

    // ------------------------------------------------------------------ state

    public PlayerState State => _state;

    /// <summary>The folder that was opened with <see cref="LoadFolderAsync"/>; null while playing a playlist file.</summary>
    public string? LibraryFolder => _libraryRoot;

    /// <summary>
    /// The playlist file that was opened with <see cref="LoadPlaylistFileAsync"/> (or last saved with
    /// <see cref="SavePlaylist"/> while playing one); null while playing a folder.
    /// </summary>
    public string? PlaylistFilePath => _playlistFile;

    /// <summary>
    /// True when tracks were deleted from, or added to, the opened playlist file since it was opened or saved, so
    /// the file no longer matches the list. Ask the user whether to save it (<see cref="SavePlaylist"/>) before
    /// opening something else.
    /// </summary>
    public bool IsPlaylistModified => _playlistModified;

    public string? CurrentPath => _playlist.Current;
    public string? CurrentDirectory => CurrentPath is { } p ? Path.GetDirectoryName(p) : null;

    /// <summary>File and tag info of the current track (null when there is none).</summary>
    public TrackInfo? CurrentInfo => _info;

    public int TrackCount => _playlist.Count;

    /// <summary>1-based number of the current track in the play order (0 when there is none).</summary>
    public int TrackNumber => _playlist.Current == null ? 0 : _playlist.Position + 1;

    public TimeSpan Position => _engine.Position;

    public TimeSpan Duration => _engine.Current != null ? _engine.Duration : _info?.Duration ?? TimeSpan.Zero;

    /// <summary>Random order without repeats until every track has been played.</summary>
    public bool Shuffle
    {
        get => _playlist.Shuffle;
        set
        {
            if (_playlist.Shuffle == value) return;
            _playlist.SetShuffle(value);
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Crossfade length in seconds; 0 turns crossfading off.</summary>
    public double CrossfadeSeconds
    {
        get => _crossfadeSeconds;
        set => _crossfadeSeconds = Math.Clamp(value, 0, 30);
    }

    /// <summary>
    /// How long <see cref="Pause"/> takes to fade the sound out, and <see cref="Play"/> to fade it back in, in
    /// seconds; 0 does both at once. <see cref="State"/> is Paused from the start of the fade-out, and the track
    /// continues from where it became silent.
    /// </summary>
    public double PauseFadeSeconds
    {
        get => _pauseFadeSeconds;
        set => _pauseFadeSeconds = Math.Clamp(value, 0, 30);
    }

    /// <summary>0..100. Applied on a squared curve, which feels more even to the ear than a linear one.</summary>
    public int Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0, 100);
            ApplyVolume();
        }
    }

    private void ApplyVolume()
    {
        double v = _volume / 100.0;
        _engine.SetVolume(v * v);
    }
    // ------------------------------------------------------------------ loading and transport

    /// <summary>The audio file extensions the player plays (".mp3", ".m4a", ...).</summary>
    public static IReadOnlyList<string> SupportedExtensions => Playlist.Extensions;

    /// <summary>True if the file is one the player plays, judged by its extension.</summary>
    public static bool IsSupportedFile(string path) => Playlist.IsTrackFile(path);

    /// <summary>True if the file is a playlist the player opens (.afpl, .m3u, .m3u8), judged by its extension.</summary>
    public static bool IsPlaylistFile(string path) => PlaylistFile.IsPlaylistFile(path);

    /// <summary>
    /// Scans the folder and all its subfolders for audio files (on a worker thread) and replaces the playlist.
    /// Stops playback; starts the first track if <paramref name="play"/> is true.
    /// If <paramref name="startTrack"/> is one of the tracks found, it becomes the current (and, in shuffle
    /// mode, the first) track instead.
    /// </summary>
    public async Task LoadFolderAsync(string folder, bool play, string? startTrack = null)
    {
        ThrowIfDisposed();
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        string? wanted = startTrack == null ? null : Path.GetFullPath(startTrack);
        var (files, index, start) = await Task.Run(() =>
        {
            List<string> found = Playlist.Scan(root);
            // The scan spells the path the way the file system does, which can differ in case from what we were given.
            string? match = wanted == null ? null
                : found.Find(f => string.Equals(f, wanted, StringComparison.OrdinalIgnoreCase));
            return (found, new ConcurrentDictionary<string, TrackSummary>(
                found.Select(f => KeyValuePair.Create(f, TrackSummary.FromFileName(f)))), match);
        });
        ThrowIfDisposed();

        _libraryRoot = root;
        _playlistFile = null;
        _playlistModified = false;
        ReplaceTracks(files, index, start, play, notice: null);
    }

    /// <summary>
    /// Reads a playlist file (.afpl, .m3u, .m3u8) on a worker thread and replaces the playlist with its tracks, in
    /// the file's order. Tracks that no longer exist are left out (the returned counts say how many). Stops
    /// playback; starts the first track if <paramref name="play"/> is true. While a playlist file is playing,
    /// folders cannot be deleted (<see cref="CanDeleteCurrentDirectory"/> is false), only single tracks.
    /// Throws if the playlist file itself cannot be read; the current playlist is then left as it was.
    /// </summary>
    public async Task<PlaylistFileContents> LoadPlaylistFileAsync(string file, bool play)
    {
        ThrowIfDisposed();
        string full = Path.GetFullPath(file);
        var (contents, index) = await Task.Run(() =>
        {
            PlaylistFileContents c = PlaylistFile.Read(full);
            return (c, new ConcurrentDictionary<string, TrackSummary>(
                c.Tracks.Select(f => KeyValuePair.Create(f, TrackSummary.FromFileName(f)))));
        });
        ThrowIfDisposed();

        _libraryRoot = null;
        _playlistFile = full;
        _playlistModified = false;

        var skipped = new List<string>();
        if (contents.MissingCount > 0) skipped.Add($"{contents.MissingCount} missing");
        if (contents.UnsupportedCount > 0) skipped.Add($"{contents.UnsupportedCount} unsupported");
        string? notice = skipped.Count > 0 ? "Playlist: skipped " + string.Join(" and ", skipped) + " track(s)" : null;

        ReplaceTracks(contents.Tracks.ToList(), index, null, play, notice);
        return contents;
    }

    /// <summary>
    /// Adds tracks to the list being played and starts the first of them right away (with the usual crossfade).
    /// Each path can be a music file or a folder; a folder adds every music file in it and its subfolders, sorted
    /// by folder and name. Tracks already in the list are not added twice; if the first one was already there, it
    /// is simply played. New tracks go at the end of the list (in shuffle mode they play next, before the rest of
    /// the round). While a playlist file is playing, adding marks it modified (<see cref="IsPlaylistModified"/>).
    /// Returns how many tracks were added; nothing happens if the paths hold no music files.
    /// </summary>
    public async Task<int> AddAndPlayAsync(IEnumerable<string> paths)
    {
        ThrowIfDisposed();
        List<string> requested = paths.ToList();
        List<string> files = await Task.Run(() =>
        {
            var list = new List<string>();
            foreach (string p in requested)
            {
                string full = Path.GetFullPath(p);
                if (Directory.Exists(full)) list.AddRange(Playlist.Scan(full));
                else if (File.Exists(full) && Playlist.IsTrackFile(full)) list.Add(full);
            }
            return list;
        });
        ThrowIfDisposed();
        if (files.Count == 0) return 0;

        List<string> added = _playlist.AddTracks(files);
        if (added.Count > 0)
        {
            if (_playlistFile != null) _playlistModified = true;
            AddToSearchIndex(added);
        }

        string notice = added.Count == 0 ? "Already in the list"
            : added.Count == 1 ? "Added 1 track"
            : $"Added {added.Count} tracks";
        StartTrack(_playlist.Current, automatic: false, notice);
        return added.Count;
    }

    /// <summary>
    /// Saves the tracks being played as a playlist file, in list order (for a folder: sorted by folder and name, so
    /// the folder structure is kept; for a playlist: its own order, without the deleted tracks). The extension
    /// picks the format: .afpl, or M3U (.m3u/.m3u8). While a playlist file is playing, the saved file becomes the
    /// opened playlist and <see cref="IsPlaylistModified"/> is cleared. Throws if the file cannot be written.
    /// </summary>
    public void SavePlaylist(string file)
    {
        ThrowIfDisposed();
        string full = Path.GetFullPath(file);
        var index = _searchIndex;
        PlaylistFile.Write(full, _playlist.Tracks.ToList(),
            p => index.TryGetValue(p, out TrackSummary? t) ? t : null);

        if (_playlistFile != null)
        {
            _playlistFile = full;
            _playlistModified = false;
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ReplaceTracks(List<string> files, ConcurrentDictionary<string, TrackSummary> index,
                               string? start, bool play, string? notice)
    {
        _engine.Stop();
        _advanceWhenResumed = false;
        _state = PlayerState.Stopped;
        _playlist.SetTracks(files, start);
        StartSearchIndex(files, index);
        RefreshInfo();

        if (play && _playlist.Current is { } first)
        {
            StartTrack(first, automatic: false, notice);
        }
        else
        {
            TrackChanged?.Invoke(this, EventArgs.Empty);
            StateChanged?.Invoke(this, EventArgs.Empty);
            if (notice != null) Notice?.Invoke(this, notice);
        }
    }

    /// <summary>Starts the current track, or resumes if paused.</summary>
    public void Play()
    {
        ThrowIfDisposed();
        if (_state == PlayerState.Paused) Resume();
        else if (_state == PlayerState.Stopped && _playlist.Current is { } current) StartTrack(current, automatic: false);
    }

    /// <summary>Pauses, fading out first if <see cref="PauseFadeSeconds"/> is set.</summary>
    public void Pause()
    {
        ThrowIfDisposed();
        if (_state != PlayerState.Playing) return;
        _engine.Pause(_pauseFadeSeconds);
        _state = PlayerState.Paused;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Next()
    {
        ThrowIfDisposed();
        if (_playlist.Count == 0) return;
        StartTrack(_playlist.MoveNext(), automatic: false);
    }

    /// <summary>Goes to the previous track; after the first 3 seconds it restarts the current track instead.</summary>
    public void Previous()
    {
        ThrowIfDisposed();
        if (_playlist.Count == 0) return;
        if (_state != PlayerState.Stopped && _engine.Position.TotalSeconds > 3)
        {
            _engine.Seek(TimeSpan.Zero);
            return;
        }
        StartTrack(_playlist.MovePrevious(), automatic: false);
    }

    public void Seek(TimeSpan position)
    {
        ThrowIfDisposed();
        if (_state != PlayerState.Stopped) _engine.Seek(position);
    }

    // ------------------------------------------------------------------ searching

    /// <summary>False while the tags of the opened folder are still being read in the background.</summary>
    public bool IsSearchIndexReady => _searchIndexReady;

    /// <summary>
    /// Finds tracks whose title, artist, album or file name contain every word of the query, ignoring case and
    /// accents. Best matches come first; an empty query returns the tracks in library order. Until
    /// <see cref="IsSearchIndexReady"/> is true, tracks not read yet match on their file name only.
    /// </summary>
    public IReadOnlyList<TrackSummary> SearchTracks(string query, int maxResults = 100)
    {
        ThrowIfDisposed();
        string[] words = TrackSummary.SplitQuery(query);
        IEnumerable<TrackSummary> tracks = _playlist.Tracks.Select(p => _searchIndex[p]);
        if (words.Length > 0)
            tracks = tracks.Where(t => t.Matches(words)).OrderBy(t => t.Rank(words));
        return tracks.Take(Math.Max(0, maxResults)).ToList();
    }

    /// <summary>
    /// Plays a track from the playlist right away. Returns false if it is not in the playlist. In shuffle mode the
    /// rest of the round is kept, so the other tracks still play once each.
    /// </summary>
    public bool PlayTrack(string path)
    {
        ThrowIfDisposed();
        if (!_playlist.MoveTo(path)) return false;
        StartTrack(path, automatic: false);
        return true;
    }

    private void StartSearchIndex(List<string> files, ConcurrentDictionary<string, TrackSummary> index)
    {
        _indexCancel?.Cancel();
        var cancel = new CancellationTokenSource();
        _indexCancel = cancel;
        _searchIndex = index;
        _searchIndexReady = false;

        CancellationToken token = cancel.Token;
        _ = Task.Run(() =>
        {
            foreach (string file in files)
            {
                if (token.IsCancellationRequested) return;
                lock (_fileLock) { index[file] = TrackSummary.Read(file); }
            }
            _context.Post(_ =>
            {
                if (token.IsCancellationRequested || _disposed) return;
                _searchIndexReady = true;
                SearchIndexReady?.Invoke(this, EventArgs.Empty);
            }, null);
        }, token);
    }

    /// <summary>Makes added tracks searchable: by file name at once, by their tags once those are read in the background.</summary>
    private void AddToSearchIndex(List<string> files)
    {
        var index = _searchIndex;
        foreach (string f in files) index.TryAdd(f, TrackSummary.FromFileName(f));

        CancellationToken token = _indexCancel?.Token ?? CancellationToken.None;   // a new folder or playlist stops it
        _ = Task.Run(() =>
        {
            foreach (string file in files)
            {
                if (token.IsCancellationRequested) return;
                lock (_fileLock) { index[file] = TrackSummary.Read(file); }
            }
        }, token);
    }

    // ------------------------------------------------------------------ deleting

    /// <summary>
    /// Deletes the current track's file and plays the next track. Ask the user first.
    /// Throws (and leaves the player stopped, playlist unchanged) if the file cannot be deleted.
    /// </summary>
    /// <param name="confirmedPath">The track the user agreed to delete (<see cref="CurrentPath"/> when asking). If another
    /// track has become current since, nothing is deleted and InvalidOperationException is thrown.</param>
    /// <param name="useRecycleBin">False deletes the file permanently.</param>
    public void DeleteCurrentTrack(string confirmedPath, bool useRecycleBin = true)
    {
        ThrowIfDisposed();
        string path = _playlist.Current ?? throw new InvalidOperationException("There is no current track.");
        if (!string.Equals(path, confirmedPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Another track is playing now, so nothing was deleted.");

        ReleaseFiles();                       // Windows will not delete a file that is still open
        try
        {
            lock (_fileLock) { _files.DeleteFile(path, useRecycleBin); }
        }
        catch
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
            throw;
        }

        if (_playlistFile != null) _playlistModified = true;
        string? next = _playlist.RemoveCurrentAndAdvance();
        FinishRemoval(next, "Deleted: " + Path.GetFileName(path));
    }

    /// <summary>
    /// True if the current track's folder may be deleted. False when there is no track, when the track is
    /// directly in the opened library folder (deleting that would delete the whole library), and always while a
    /// playlist file is playing (its tracks can come from anywhere, so a folder is not "part of" the playlist).
    /// </summary>
    public bool CanDeleteCurrentDirectory
    {
        get
        {
            string? dir = CurrentDirectory;
            if (dir == null || _libraryRoot == null || _playlistFile != null) return false;
            string d = Normalize(dir), root = Normalize(_libraryRoot);
            string prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
            return !string.Equals(d, root, StringComparison.OrdinalIgnoreCase)
                   && d.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Counts what <see cref="DeleteCurrentDirectory"/> would remove, for the confirmation prompt.</summary>
    public DirectoryDeletionPreview GetCurrentDirectoryDeletionPreview()
    {
        ThrowIfDisposed();
        string dir = CurrentDirectory ?? throw new InvalidOperationException("There is no current track.");

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = 0,             // hidden/system files are deleted too, so count them
        };
        int files = 0;
        long bytes = 0;
        foreach (string f in Directory.EnumerateFiles(dir, "*", options))
        {
            files++;
            try { bytes += new FileInfo(f).Length; } catch { /* vanished or unreadable */ }
        }
        return new DirectoryDeletionPreview(dir, files, _playlist.CountUnder(dir), bytes);
    }

    /// <summary>
    /// Deletes the folder containing the current track (normally a whole album), including subfolders, removes
    /// its tracks from the playlist and plays the next track outside it. Ask the user first.
    /// Refuses (InvalidOperationException) if <see cref="CanDeleteCurrentDirectory"/> is false.
    /// </summary>
    /// <param name="confirmedFolder">The folder the user agreed to delete (<see cref="DirectoryDeletionPreview.FolderPath"/>).
    /// If the current track is in another folder by now, nothing is deleted and InvalidOperationException is thrown.</param>
    /// <param name="useRecycleBin">False deletes the folder permanently.</param>
    public void DeleteCurrentDirectory(string confirmedFolder, bool useRecycleBin = true)
    {
        ThrowIfDisposed();
        string dir = CurrentDirectory ?? throw new InvalidOperationException("There is no current track.");
        if (!string.Equals(dir, confirmedFolder, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("A track in another folder is playing now, so nothing was deleted.");
        if (!CanDeleteCurrentDirectory)
            throw new InvalidOperationException(_playlistFile != null
                ? "Folders cannot be deleted while a playlist file is playing."
                : "The current track is directly in the opened folder; deleting its folder would delete the whole library.");

        ReleaseFiles();
        try
        {
            lock (_fileLock) { _files.DeleteDirectory(dir, useRecycleBin); }
        }
        catch
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
            throw;
        }

        string? next = _playlist.RemoveDirectoryAndAdvance(dir);
        FinishRemoval(next, "Deleted folder: " + Path.GetFileName(dir));
    }

    // ------------------------------------------------------------------ internals

    private void Resume()
    {
        bool reopening = !_engine.IsOutputOpen;
        try
        {
            _engine.Resume(_pauseFadeSeconds);
        }
        catch (SoundDeviceException)
        {
            Notice?.Invoke(this, NoSoundNotice);     // still paused, so Play tries again from the same place
            return;
        }
        if (_advanceWhenResumed)
        {
            // The track reached its end while pausing: carry on with the next one.
            StartTrack(_playlist.MoveNext(), automatic: true);
            return;
        }
        _state = PlayerState.Playing;
        StateChanged?.Invoke(this, EventArgs.Empty);
        if (reopening) Notice?.Invoke(this, "Sound is back");
    }

    /// <summary>The sound output stopped by itself: pause, so the track can continue from here once it works again.</summary>
    private void OnOutputFailed(Exception? error)
    {
        if (_disposed || _state != PlayerState.Playing || _engine.IsOutputOpen) return;   // stale: already opened again
        _state = PlayerState.Paused;
        StateChanged?.Invoke(this, EventArgs.Empty);
        Notice?.Invoke(this, error is null or NAudio.MmException
            ? "The sound device stopped working. Press Play to try again"
            : "Playback stopped: " + error.Message);
    }

    private void OnPauseFaded()
    {
        if (!_disposed && _state == PlayerState.Paused) _engine.FinishPause();
    }

    private void OnTrackEnding(object track)
    {
        if (_disposed || !ReferenceEquals(track, _engine.Current)) return;   // stale: the user already skipped
        if (_state == PlayerState.Paused) { _advanceWhenResumed = true; return; }
        if (_state != PlayerState.Playing) return;
        StartTrack(_playlist.MoveNext(), automatic: true);
    }

    /// <summary>
    /// Plays the given track (skipping unreadable files) and raises the change events. Without a sound device it
    /// stays on the track, stopped.
    /// </summary>
    private void StartTrack(string? path, bool automatic, string? notice = null)
    {
        var notes = new List<string>();
        if (notice != null) notes.Add(notice);

        bool started = false;
        int attempts = 0;
        int maxAttempts = Math.Max(1, _playlist.Count);
        while (path != null && attempts++ < maxAttempts)
        {
            try
            {
                double fade = _crossfadeSeconds;
                double transition = automatic ? fade : Math.Min(fade, ManualFadeSeconds);
                _engine.Play(path, transition, fade);
                _engine.Resume(0);
                started = true;
            }
            catch (SoundDeviceException)
            {
                notes.Add(NoSoundNotice);
                break;
            }
            catch (Exception)
            {
                notes.Add("Skipped unreadable file: " + Path.GetFileName(path));
                path = _playlist.MoveNext();
            }
            if (started) break;
        }

        _advanceWhenResumed = false;
        if (started)
        {
            _state = PlayerState.Playing;
        }
        else
        {
            _engine.Stop();
            _state = PlayerState.Stopped;
        }

        RefreshInfo();
        TrackChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
        if (notes.Count > 0) Notice?.Invoke(this, string.Join("; ", notes));
    }

    private void FinishRemoval(string? next, string notice)
    {
        if (next == null)
        {
            RefreshInfo();
            TrackChanged?.Invoke(this, EventArgs.Empty);
            StateChanged?.Invoke(this, EventArgs.Empty);
            Notice?.Invoke(this, notice + " - no tracks left");
        }
        else
        {
            StartTrack(next, automatic: false, notice);
        }
    }

    private void ReleaseFiles()
    {
        _engine.Stop();
        _advanceWhenResumed = false;
        _state = PlayerState.Stopped;
    }

    private void RefreshInfo()
    {
        string? path = _playlist.Current;
        if (path == null)
        {
            _infoPath = null;
            _info = null;
        }
        else if (path != _infoPath)
        {
            _info = TrackInfo.Read(path);
            _infoPath = path;
        }
    }

    private static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _indexCancel?.Cancel();
        _engine.Dispose();
    }
}
