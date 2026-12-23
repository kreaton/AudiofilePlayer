using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AudiofilePlayer.Core;

namespace AudiofilePlayer.Wpf;

/// <summary>A row in the favorites card; <paramref name="IsAvailable"/> is false when the folder is gone or its drive is not connected.</summary>
internal sealed record FavoriteFolder(string Path, string Name, bool IsAvailable);

/// <summary>Adapts <see cref="MusicPlayer"/> for data binding. No controls are touched here.</summary>
internal sealed class PlayerViewModel : INotifyPropertyChanged, IDisposable
{
    /// <summary>true = deleted files/folders go to the Recycle Bin (recoverable); false = deleted permanently.</summary>
    private static readonly bool UseRecycleBin = true;

    private const string Dash = "-";
    private const string PlayGlyph = "", PauseGlyph = "";

    private readonly IDialogService _dialogs;
    private readonly MusicPlayer _player;
    private readonly Settings _settings = Settings.Load();
    private readonly string? _startPath;
    private readonly DispatcherTimer _timer;
    private readonly SemaphoreSlim _loadGate = new(1, 1);   // one folder load at a time, in the order asked
    private string _note = "";

    /// <param name="startPath">A folder or file from the command line ("Open with"), opened instead of the saved folder.</param>
    public PlayerViewModel(IDialogService dialogs, string? startPath)
    {
        _dialogs = dialogs;
        _startPath = startPath;
        _player = new MusicPlayer();

        // Initial option values come from the saved settings.
        _shuffle = _settings.Shuffle;
        _crossfadeEnabled = _settings.Crossfade;
        _crossfadeSeconds = _settings.CrossfadeSeconds;
        _volume = _settings.Volume;
        _trackNotifications = _settings.TrackNotifications;
        _deleteWithoutConfirmation = _settings.DeleteTrackWithoutConfirmation;
        _player.Shuffle = _shuffle;
        ApplyCrossfade();
        _player.Volume = (int)Math.Round(_volume);

        OpenFolderCommand = new RelayCommand(async () => await OpenFolderAsync(), () => !IsBusy);
        PlayPauseCommand = new RelayCommand(TogglePlayPause, () => HasTracks && !IsPromptOpen);
        PreviousCommand = new RelayCommand(_player.Previous, () => HasTracks && !IsPromptOpen);
        NextCommand = new RelayCommand(_player.Next, () => HasTracks && !IsPromptOpen);
        DeleteTrackCommand = new RelayCommand(async () => await DeleteTrackAsync(), () => CanDeleteTrack && !IsPromptOpen);
        DeleteFolderCommand = new RelayCommand(async () => await DeleteFolderAsync(), () => CanDeleteFolder && !IsPromptOpen);
        ToggleFavoriteCommand = new RelayCommand(ToggleFavorite, () => HasFolder);
        OpenPlaylistCommand = new RelayCommand(async () => await OpenPlaylistAsync(), () => !IsBusy);
        SavePlaylistCommand = new RelayCommand(SavePlaylistAs, () => HasTracks && !IsBusy);

        _player.StateChanged += (_, _) => RefreshState();
        _player.TrackChanged += (_, _) =>
        {
            _note = "";
            RefreshTrack();
            RefreshState();
            TrackChanged?.Invoke(this, EventArgs.Empty);
        };
        _player.Notice += (_, message) =>
        {
            _note = message;
            RefreshState();
        };

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += (_, _) => OnTick();
        _timer.Start();

        RefreshTrack();
        RefreshState();
    }

    // ------------------------------------------------------------------ binding plumbing

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }

    // ------------------------------------------------------------------ for the OS integrations (media overlay, taskbar, notifications)

    /// <summary>The current track changed; <see cref="CurrentInfo"/> and <see cref="CurrentPath"/> are up to date.</summary>
    public event EventHandler? TrackChanged;

    public TrackInfo? CurrentInfo => _player.CurrentInfo;
    public string? CurrentPath => _player.CurrentPath;
    public TimeSpan Position => _player.Position;
    public TimeSpan Duration => _player.Duration;

    // ------------------------------------------------------------------ commands

    public ICommand OpenFolderCommand { get; }
    public ICommand PlayPauseCommand { get; }
    public ICommand PreviousCommand { get; }
    public ICommand NextCommand { get; }
    public ICommand DeleteTrackCommand { get; }
    public ICommand DeleteFolderCommand { get; }
    public ICommand ToggleFavoriteCommand { get; }
    public ICommand OpenPlaylistCommand { get; }
    public ICommand SavePlaylistCommand { get; }

    // ------------------------------------------------------------------ track display

    private string _windowTitle = "Audiofile Player";
    private string _heading = "Open a folder to start";
    private string _subHeading = "Choose a folder with music files";
    private string _folderText = "No folder selected";
    private string _fileName = Dash, _folderPath = Dash, _details = Dash;
    private string _title = Dash, _artist = Dash, _album = Dash, _year = Dash, _trackNo = Dash, _genre = Dash, _comment = Dash;
    private ImageSource? _cover;
    private bool _hasCover;
    private Color _accent = CoverPalette.Default;

    public string WindowTitle { get => _windowTitle; private set => Set(ref _windowTitle, value); }
    public string Heading { get => _heading; private set => Set(ref _heading, value); }
    public string SubHeading { get => _subHeading; private set => Set(ref _subHeading, value); }
    public string FolderText { get => _folderText; private set => Set(ref _folderText, value); }
    public string FileName { get => _fileName; private set => Set(ref _fileName, value); }
    public string FolderPath { get => _folderPath; private set => Set(ref _folderPath, value); }
    public string Details { get => _details; private set => Set(ref _details, value); }
    public string Title { get => _title; private set => Set(ref _title, value); }
    public string Artist { get => _artist; private set => Set(ref _artist, value); }
    public string Album { get => _album; private set => Set(ref _album, value); }
    public string Year { get => _year; private set => Set(ref _year, value); }
    public string TrackNo { get => _trackNo; private set => Set(ref _trackNo, value); }
    public string Genre { get => _genre; private set => Set(ref _genre, value); }
    public string Comment { get => _comment; private set => Set(ref _comment, value); }
    public ImageSource? CoverArt { get => _cover; private set => Set(ref _cover, value); }
    public bool HasCover { get => _hasCover; private set => Set(ref _hasCover, value); }
    public Color Accent { get => _accent; private set => Set(ref _accent, value); }

    private static string Show(string? text) =>
        string.IsNullOrWhiteSpace(text) ? Dash : text.Replace("\r", " ").Replace("\n", " ");

    private void RefreshTrack()
    {
        string? path = _player.CurrentPath;
        TrackInfo? info = _player.CurrentInfo;

        if (path == null || info == null)
        {
            FileName = FolderPath = Details = Dash;
            Title = Artist = Album = Year = TrackNo = Genre = Comment = Dash;
            bool opened = _player.LibraryFolder != null || _player.PlaylistFilePath != null;
            Heading = opened ? "No tracks" : "Open a folder to start";
            SubHeading = !opened ? "Choose a folder with music files"
                : _player.PlaylistFilePath != null ? "No music files of this playlist were found"
                : "No music files left in this folder";
            WindowTitle = "Audiofile Player";
            SetCover(null);
            UpdatePosition(TimeSpan.Zero, TimeSpan.Zero);
            return;
        }

        FileName = Show(Path.GetFileName(path));
        FolderPath = Show(Path.GetDirectoryName(path));
        Details = Show(info.Details);
        Title = Show(info.Title);
        Artist = Show(info.Artist);
        Album = Show(info.Album);
        Year = Show(info.Year);
        TrackNo = Show(info.TrackNo);
        Genre = Show(info.Genre);
        Comment = Show(info.Comment);

        bool hasTitle = !string.IsNullOrWhiteSpace(info.Title);
        bool hasArtist = !string.IsNullOrWhiteSpace(info.Artist);
        bool hasAlbum = !string.IsNullOrWhiteSpace(info.Album);

        Heading = hasTitle ? info.Title : Path.GetFileNameWithoutExtension(path);
        SubHeading = hasArtist && hasAlbum ? info.Artist + " • " + info.Album
            : hasArtist ? info.Artist
            : hasAlbum ? info.Album
            : Path.GetFileName(Path.GetDirectoryName(path)) ?? "";
        WindowTitle = (hasArtist && hasTitle ? info.Artist + " - " + info.Title : Heading) + " - Audiofile Player";

        SetCover(info.CoverArt);
        UpdatePosition(TimeSpan.Zero, _player.Duration);
    }

    private void SetCover(byte[]? data)
    {
        ImageSource? image = null;
        Color accent = CoverPalette.Default;

        if (data is { Length: > 0 })
        {
            try
            {
                var bmp = new BitmapImage();
                using (var ms = new MemoryStream(data))
                {
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth = 640;
                    bmp.StreamSource = ms;
                    bmp.EndInit();
                }
                bmp.Freeze();
                image = bmp;
                accent = CoverPalette.FromImage(bmp);
            }
            catch
            {
                image = null;     // unsupported or corrupt picture: show the placeholder
            }
        }

        CoverArt = image;
        HasCover = image != null;
        Accent = accent;
    }

    // ------------------------------------------------------------------ state display

    private bool _isPlaying, _hasTracks, _canDeleteTrack, _canDeleteFolder, _isSeekable, _isBusy, _isPlaylist, _isPlaylistModified;
    private string _playPauseGlyph = PlayGlyph, _playPauseTip = "Play";
    private string _statusText = "", _trackText = "No tracks";

    public bool IsPlaying { get => _isPlaying; private set => Set(ref _isPlaying, value); }
    public bool HasTracks { get => _hasTracks; private set => Set(ref _hasTracks, value); }
    public bool CanDeleteTrack { get => _canDeleteTrack; private set => Set(ref _canDeleteTrack, value); }
    public bool CanDeleteFolder { get => _canDeleteFolder; private set => Set(ref _canDeleteFolder, value); }
    public bool IsSeekable { get => _isSeekable; private set => Set(ref _isSeekable, value); }
    public bool IsBusy { get => _isBusy; private set => Set(ref _isBusy, value); }

    /// <summary>A playlist file is playing (not a folder).</summary>
    public bool IsPlaylist { get => _isPlaylist; private set => Set(ref _isPlaylist, value); }

    /// <summary>Tracks were deleted from or added to the playing playlist file, and it has not been saved since.</summary>
    public bool IsPlaylistModified { get => _isPlaylistModified; private set => Set(ref _isPlaylistModified, value); }
    public string PlayPauseGlyph { get => _playPauseGlyph; private set => Set(ref _playPauseGlyph, value); }
    public string PlayPauseTip { get => _playPauseTip; private set => Set(ref _playPauseTip, value); }
    public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }
    public string TrackText { get => _trackText; private set => Set(ref _trackText, value); }

    private void RefreshState()
    {
        PlayerState state = _player.State;
        bool has = _player.TrackCount > 0;

        IsPlaying = state == PlayerState.Playing;
        HasTracks = has;
        CanDeleteTrack = has && _player.CurrentPath != null;
        CanDeleteFolder = has && _player.CanDeleteCurrentDirectory;
        IsSeekable = state != PlayerState.Stopped;
        PlayPauseGlyph = IsPlaying ? PauseGlyph : PlayGlyph;
        PlayPauseTip = IsPlaying ? "Pause (Space)" : "Play (Space)";

        IsPlaylist = _player.PlaylistFilePath != null;
        IsPlaylistModified = _player.IsPlaylistModified;
        if (_player.PlaylistFilePath is { } playlist)
            FolderText = "Playlist: " + playlist + (_player.IsPlaylistModified ? "  (changed, not saved)" : "");
        else if (_player.LibraryFolder is { } folder)
            FolderText = folder;

        TrackText = has ? $"Track {_player.TrackNumber} of {_player.TrackCount}" : "No tracks";
        string mode = _player.Shuffle ? "shuffle" : "in order";
        StatusText = $"{state} • {TrackText} ({mode})" + (_note.Length > 0 ? " • " + _note : "");

        CommandManager.InvalidateRequerySuggested();
    }

    // ------------------------------------------------------------------ position / seeking

    private double _position, _duration = 1;
    private string _positionText = "0:00", _durationText = "0:00";

    public double PositionSeconds { get => _position; private set => Set(ref _position, value); }
    public double DurationSeconds { get => _duration; private set => Set(ref _duration, value); }
    public string PositionText { get => _positionText; private set => Set(ref _positionText, value); }
    public string DurationText { get => _durationText; private set => Set(ref _durationText, value); }

    /// <summary>True while the position slider is being updated by the timer (so the view ignores it).</summary>
    public bool IsUpdatingPosition { get; private set; }

    /// <summary>True while the user drags the position slider.</summary>
    public bool IsSeeking { get; private set; }

    private void UpdatePosition(TimeSpan position, TimeSpan duration)
    {
        IsUpdatingPosition = true;
        try
        {
            DurationSeconds = Math.Max(1, duration.TotalSeconds);
            PositionSeconds = Math.Min(position.TotalSeconds, DurationSeconds);
            PositionText = TrackInfo.FormatTime(position);
            DurationText = TrackInfo.FormatTime(duration);
        }
        finally
        {
            IsUpdatingPosition = false;
        }
    }

    private void OnTick()
    {
        if (_player.State == PlayerState.Stopped || IsSeeking) return;
        UpdatePosition(_player.Position, _player.Duration);
    }

    public void BeginSeek() => IsSeeking = true;

    public void PreviewSeek(double seconds) => PositionText = TrackInfo.FormatTime(TimeSpan.FromSeconds(seconds));

    public void EndSeek(double seconds)
    {
        IsSeeking = false;
        SeekTo(seconds);
    }

    public void SeekTo(double seconds) => _player.Seek(TimeSpan.FromSeconds(seconds));

    /// <summary>Keyboard seek: jumps relative to the current position.</summary>
    public void SeekBy(double seconds)
    {
        if (IsSeeking || !IsSeekable) return;
        _player.Seek(_player.Position + TimeSpan.FromSeconds(seconds));
        UpdatePosition(_player.Position, _player.Duration);
    }

    // ------------------------------------------------------------------ options

    private bool _shuffle, _crossfadeEnabled, _trackNotifications, _deleteWithoutConfirmation;
    private double _crossfadeSeconds, _volume;

    public bool Shuffle
    {
        get => _shuffle;
        set { if (Set(ref _shuffle, value)) _player.Shuffle = value; }
    }

    public bool CrossfadeEnabled
    {
        get => _crossfadeEnabled;
        set { if (Set(ref _crossfadeEnabled, value)) ApplyCrossfade(); }
    }

    public double CrossfadeSeconds
    {
        get => _crossfadeSeconds;
        set { if (Set(ref _crossfadeSeconds, Math.Round(value))) ApplyCrossfade(); }
    }

    /// <summary>Show a Windows notification when a new track starts while the window is in the background.</summary>
    public bool TrackNotifications
    {
        get => _trackNotifications;
        set => Set(ref _trackNotifications, value);
    }

    /// <summary>Delete track skips the confirmation card. Deleting a folder is always confirmed.</summary>
    public bool DeleteWithoutConfirmation
    {
        get => _deleteWithoutConfirmation;
        set => Set(ref _deleteWithoutConfirmation, value);
    }

    public double Volume
    {
        get => _volume;
        set { if (Set(ref _volume, value)) _player.Volume = (int)Math.Round(value); }
    }

    private void ApplyCrossfade() => _player.CrossfadeSeconds = _crossfadeEnabled ? _crossfadeSeconds : 0;

    // ------------------------------------------------------------------ search

    /// <summary>All tags have been read: a search that is on screen should be run again.</summary>
    public event EventHandler? SearchIndexReady
    {
        add => _player.SearchIndexReady += value;
        remove => _player.SearchIndexReady -= value;
    }

    public bool IsSearchIndexReady => _player.IsSearchIndexReady;

    public IReadOnlyList<TrackSummary> SearchTracks(string query, int maxResults) => _player.SearchTracks(query, maxResults);

    public void PlayTrack(string path) => _player.PlayTrack(path);

    // ------------------------------------------------------------------ favorite folders

    private bool _isFavorite, _hasFolder;

    /// <summary>The opened folder is one of the favorites.</summary>
    public bool IsFavorite { get => _isFavorite; private set => Set(ref _isFavorite, value); }

    /// <summary>A folder is open, so it can be starred.</summary>
    public bool HasFolder { get => _hasFolder; private set => Set(ref _hasFolder, value); }

    private static string NormalizeFolder(string path)
    {
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch { return path; }
    }

    private int FavoriteIndex(string path)
    {
        string folder = NormalizeFolder(path);
        return _settings.FavoriteFolders.FindIndex(f => string.Equals(NormalizeFolder(f), folder, StringComparison.OrdinalIgnoreCase));
    }

    private void RefreshFavorite()
    {
        string? folder = _player.LibraryFolder;
        HasFolder = folder != null;
        IsFavorite = folder != null && FavoriteIndex(folder) >= 0;
    }

    /// <summary>Stars the opened folder, or un-stars it if it already is a favorite.</summary>
    private void ToggleFavorite()
    {
        string? folder = _player.LibraryFolder;
        if (folder == null) return;

        int index = FavoriteIndex(folder);
        if (index >= 0) _settings.FavoriteFolders.RemoveAt(index);
        else _settings.FavoriteFolders.Add(NormalizeFolder(folder));
        _settings.Save();
        RefreshFavorite();
    }

    /// <summary>The favorites, sorted by name, each marked with whether it can be opened right now.</summary>
    public IReadOnlyList<FavoriteFolder> GetFavorites() =>
        _settings.FavoriteFolders
            .Select(f => new FavoriteFolder(f, FolderName(f), Directory.Exists(f)))
            .OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(f => f.Path, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    private static string FolderName(string path)
    {
        string trimmed = Path.TrimEndingDirectorySeparator(path);
        string name = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(name) ? path : name;     // a drive root such as D:\
    }

    public void RemoveFavorite(string path)
    {
        int index = FavoriteIndex(path);
        if (index < 0) return;
        _settings.FavoriteFolders.RemoveAt(index);
        _settings.Save();
        RefreshFavorite();
    }

    /// <summary>Opens a favorite like choosing it with "Open folder": loaded and ready on its first track, not playing.</summary>
    public async Task OpenFavoriteAsync(string path)
    {
        if (IsBusy || !Directory.Exists(path)) return;
        _openRequested = true;
        await LoadFolderAsync(path, play: false);
    }

    // ------------------------------------------------------------------ actions

    public async Task InitializeAsync()
    {
        if (_openRequested) return;     // a drop or hand-over came first and is what the user wants now
        if (_startPath != null)
        {
            await OpenPathCoreAsync(_startPath);
            return;
        }
        string? playlist = _settings.PlaylistFile;
        if (!string.IsNullOrEmpty(playlist) && File.Exists(playlist))
        {
            await LoadPlaylistAsync(playlist, play: false, quiet: true);
            return;
        }
        string? dir = _settings.Folder;
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            await LoadFolderAsync(dir, play: false);
    }

    private bool _openRequested;

    /// <summary>
    /// Opens a dropped or "Open with" path. A folder or playlist file is loaded, ready on its first track, without
    /// starting playback: loading a new list never starts the music by itself. Any other file opens the folder it is
    /// in; a playable audio file is a request for that very track, so playback starts with it.
    /// </summary>
    public Task OpenPathAsync(string path)
    {
        _openRequested = true;
        return OpenPathCoreAsync(path);
    }

    private async Task OpenPathCoreAsync(string path)
    {
        if (Directory.Exists(path))
        {
            await LoadFolderAsync(path, play: false);
        }
        else if (File.Exists(path) && MusicPlayer.IsPlaylistFile(path))
        {
            await LoadPlaylistAsync(path, play: false);
        }
        else if (File.Exists(path) && Path.GetDirectoryName(Path.GetFullPath(path)) is { } dir)
        {
            bool playable = MusicPlayer.IsSupportedFile(path);
            await LoadFolderAsync(dir, play: playable, startTrack: playable ? path : null);
        }
    }

    private async Task OpenFolderAsync()
    {
        string? dir = _dialogs.PickFolder(_player.LibraryFolder);
        if (dir != null) await LoadFolderAsync(dir, play: false);
    }

    private async Task LoadFolderAsync(string dir, bool play, string? startTrack = null)
    {
        await OfferToSavePlaylistAsync();
        await _loadGate.WaitAsync();
        IsBusy = true;
        try
        {
            await _player.LoadFolderAsync(dir, play, startTrack);
        }
        catch (Exception ex)
        {
            _dialogs.ShowMessage("Audiofile Player", "Could not read the folder:\n\n" + ex.Message, isError: true);
            return;
        }
        finally
        {
            IsBusy = false;
            _loadGate.Release();
        }

        FolderText = _player.LibraryFolder ?? dir;
        RefreshState();
        RefreshFavorite();
        if (_player.TrackCount == 0)
            _dialogs.ShowMessage("Audiofile Player", "No music files were found in that folder or its subfolders.", isError: false);
    }

    // ------------------------------------------------------------------ playlist files

    /// <summary>Where the open/save dialogs start: the playing playlist's folder, else the opened folder.</summary>
    private string? PlaylistDialogFolder =>
        _player.PlaylistFilePath is { } p ? Path.GetDirectoryName(p) : _player.LibraryFolder;

    private async Task OpenPlaylistAsync()
    {
        string? file = _dialogs.PickPlaylistToOpen(PlaylistDialogFolder);
        if (file != null) await LoadPlaylistAsync(file, play: false);
    }

    /// <param name="quiet">On start-up: don't complain about a playlist whose tracks are all gone.</param>
    private async Task LoadPlaylistAsync(string file, bool play, bool quiet = false)
    {
        await OfferToSavePlaylistAsync();
        await _loadGate.WaitAsync();
        IsBusy = true;
        PlaylistFileContents contents;
        try
        {
            contents = await _player.LoadPlaylistFileAsync(file, play);
        }
        catch (Exception ex)
        {
            _dialogs.ShowMessage("Audiofile Player", "Could not read the playlist:\n\n" + ex.Message, isError: true);
            return;
        }
        finally
        {
            IsBusy = false;
            _loadGate.Release();
        }

        RefreshState();
        RefreshFavorite();
        if (contents.Tracks.Count == 0 && !quiet)
            _dialogs.ShowMessage("Audiofile Player",
                "None of the music files in this playlist were found. They may have been moved or deleted, " +
                "or be on a drive that is not connected.", isError: false);
    }

    /// <summary>
    /// "Save as playlist": the folder (in folder order, so its structure is kept) or the playlist being played
    /// (in its order, without deleted tracks) is written to a new .afpl or .m3u file.
    /// </summary>
    private void SavePlaylistAs()
    {
        string suggested = _player.PlaylistFilePath is { } p
            ? Path.GetFileName(p)
            : (_player.LibraryFolder is { } f && Path.GetFileName(Path.TrimEndingDirectorySeparator(f)) is { Length: > 0 } name
                ? name : "Playlist") + PlaylistFile.NativeExtension;

        string? file = _dialogs.PickPlaylistToSave(PlaylistDialogFolder, suggested);
        if (file != null) TrySavePlaylist(file);
    }

    private bool TrySavePlaylist(string file)
    {
        try
        {
            _player.SavePlaylist(file);
            _note = "Saved playlist: " + Path.GetFileName(file);
            RefreshState();
            return true;
        }
        catch (Exception ex)
        {
            _dialogs.ShowMessage("Save playlist", "The playlist could not be saved:\n\n" + ex.Message, isError: true);
            return false;
        }
    }

    /// <summary>
    /// If tracks were deleted from or added to the playing playlist file, asks whether to save the playlist before
    /// something else is opened or the app closes. Not saving is harmless: deleted tracks are skipped when the
    /// playlist is opened again, and added ones are simply not in it.
    /// </summary>
    public async Task OfferToSavePlaylistAsync()
    {
        if (!_player.IsPlaylistModified || _player.PlaylistFilePath is not { } file) return;

        PauseForPrompt();
        bool save = await ConfirmAsync(
            "Save the changes to this playlist?",
            "You added or deleted tracks while playing this playlist, so the playlist file no longer matches " +
            "the list. Save the list as it is now?",
            file, "Save playlist", "Don't save");
        if (save) TrySavePlaylist(file);
        // No resume: whatever comes next (another folder or playlist, or closing) stops playback anyway.
    }

    /// <summary>
    /// Shift+drop: adds the dropped folders and music files to the list being played and starts the first of them.
    /// With nothing loaded yet, a single folder or track is opened as usual instead, and starts playing.
    /// </summary>
    public async Task AddAndPlayAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        _openRequested = true;
        if (!HasTracks && _player.LibraryFolder == null && _player.PlaylistFilePath == null && paths.Count == 1)
        {
            string path = paths[0];
            if (Directory.Exists(path)) await LoadFolderAsync(path, play: true);
            else if (Path.GetDirectoryName(Path.GetFullPath(path)) is { } dir) await LoadFolderAsync(dir, play: true, startTrack: path);
            return;
        }

        await _loadGate.WaitAsync();
        IsBusy = true;
        int added;
        try
        {
            added = await _player.AddAndPlayAsync(paths);
        }
        catch (Exception ex)
        {
            _dialogs.ShowMessage("Audiofile Player", "Could not add the tracks:\n\n" + ex.Message, isError: true);
            return;
        }
        finally
        {
            IsBusy = false;
            _loadGate.Release();
        }

        RefreshState();
        if (added == 0 && _player.CurrentPath == null)
            _dialogs.ShowMessage("Audiofile Player", "No music files were found in what you dropped.", isError: false);
    }

    private void TogglePlayPause()
    {
        if (IsPlaying) _player.Pause();
        else _player.Play();
    }

    /// <summary>Pauses while a confirmation is open so nothing advances underneath it.</summary>
    private bool PauseForPrompt()
    {
        bool wasPlaying = _player.State == PlayerState.Playing;
        if (wasPlaying) _player.Pause();
        return wasPlaying;
    }

    private void ResumeAfterPrompt(bool wasPlaying)
    {
        if (wasPlaying && !IsPromptOpen) _player.Play();
    }

    private int _openPrompts;      // a new prompt can replace one whose caller has not finished yet

    /// <summary>
    /// A confirmation is open. The window blocks its own buttons then, but the media keys, the media overlay and the
    /// taskbar buttons still reach the commands, and must not change the track the user is being asked about.
    /// </summary>
    private bool IsPromptOpen => _openPrompts > 0;

    private async Task<bool> ConfirmAsync(string title, string message, string detail, string confirmText, string cancelText = "Cancel")
    {
        _openPrompts++;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            return await _dialogs.ConfirmAsync(title, message, detail, confirmText, cancelText);
        }
        finally
        {
            _openPrompts--;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private async Task DeleteTrackAsync()
    {
        string? path = _player.CurrentPath;
        if (path == null) return;

        if (!_deleteWithoutConfirmation)
        {
            bool wasPlaying = PauseForPrompt();
            string how = UseRecycleBin ? "It will be moved to the Recycle Bin" : "It will be deleted permanently";
            bool confirmed = await ConfirmAsync(
                "Delete this track?", $"{how}, and the next track will play.", path, "Delete track");

            if (!confirmed)
            {
                ResumeAfterPrompt(wasPlaying);
                return;
            }
        }

        try
        {
            _player.DeleteCurrentTrack(path, UseRecycleBin);
        }
        catch (Exception ex)
        {
            _dialogs.ShowMessage("Delete track", "The file could not be deleted:\n\n" + ex.Message, isError: true);
        }
    }

    private async Task DeleteFolderAsync()
    {
        if (!_player.CanDeleteCurrentDirectory) return;

        DirectoryDeletionPreview preview;
        try
        {
            preview = _player.GetCurrentDirectoryDeletionPreview();
        }
        catch (Exception ex)
        {
            _dialogs.ShowMessage("Delete folder", "Could not inspect the folder:\n\n" + ex.Message, isError: true);
            return;
        }

        bool wasPlaying = PauseForPrompt();
        string how = UseRecycleBin ? "It will be moved to the Recycle Bin" : "It will be deleted permanently";
        bool confirmed = await ConfirmAsync(
            "Delete this entire folder?",
            $"It contains {preview.FileCount} file(s) in total ({preview.TrackCount} tracks, " +
            $"{preview.TotalBytes / 1048576.0:0.0} MB), including any subfolders. " +
            $"{how}, and the next track outside this folder will play.",
            preview.FolderPath,
            "Delete folder");

        if (!confirmed)
        {
            ResumeAfterPrompt(wasPlaying);
            return;
        }

        try
        {
            _player.DeleteCurrentDirectory(preview.FolderPath, UseRecycleBin);
        }
        catch (Exception ex)
        {
            _dialogs.ShowMessage("Delete folder", "The folder could not be deleted:\n\n" + ex.Message, isError: true);
        }
    }

    // ------------------------------------------------------------------ shutdown

    public void Dispose()
    {
        _timer.Stop();
        _settings.Folder = _player.LibraryFolder ?? _settings.Folder;     // a playlist keeps the last folder for later
        _settings.PlaylistFile = _player.PlaylistFilePath;
        _settings.Volume = (int)Math.Round(_volume);
        _settings.Shuffle = _shuffle;
        _settings.Crossfade = _crossfadeEnabled;
        _settings.CrossfadeSeconds = (int)_crossfadeSeconds;
        _settings.TrackNotifications = _trackNotifications;
        _settings.DeleteTrackWithoutConfirmation = _deleteWithoutConfirmation;
        _settings.Save();
        _player.Dispose();
    }
}
