using System.IO;
using AudiofilePlayer.Core;

namespace AudiofilePlayer.Wpf;

/// <summary>
/// Decides what is in the list being played: opens folders and playlist files, adds dropped tracks, and saves the
/// list as a playlist. Asks and tells the user what is needed for that.
/// </summary>
internal sealed class LibraryLoader(MusicPlayer player, IDialogService dialogs, Prompts prompts)
{
    private readonly SemaphoreSlim _gate = new(1, 1);   // one load at a time, in the order asked
    private bool _openRequested;

    /// <summary>A folder or playlist is being read.</summary>
    public bool IsBusy { get; private set; }

    public event Action? IsBusyChanged;

    /// <summary>Another folder or playlist file was opened. Comes before any message about what was in it.</summary>
    public event Action? Opened;

    /// <summary>A short note for the status line.</summary>
    public event Action<string>? Notice;

    // ------------------------------------------------------------------ opening

    /// <summary>
    /// On start-up: opens the path from the command line, else the playlist or folder of last time, without playing it.
    /// </summary>
    public async Task OpenAtStartAsync(string? startPath, string? lastPlaylist, string? lastFolder)
    {
        if (_openRequested) return;     // a drop or hand-over came first and is what the user wants now
        if (startPath != null) await OpenCoreAsync(startPath);
        else if (File.Exists(lastPlaylist)) await LoadPlaylistAsync(lastPlaylist, quiet: true);
        else if (Directory.Exists(lastFolder)) await LoadFolderAsync(lastFolder, play: false);
    }

    /// <summary>
    /// Opens a favorite, or a dropped or "Open with" path. A folder or playlist file is loaded, ready on its first
    /// track, without starting playback: loading a new list never starts the music by itself. Any other file opens the
    /// folder it is in; a playable audio file is a request for that very track, so playback starts with it.
    /// </summary>
    public Task OpenAsync(string path)
    {
        _openRequested = true;
        return OpenCoreAsync(path);
    }

    private async Task OpenCoreAsync(string path)
    {
        if (Directory.Exists(path))
        {
            await LoadFolderAsync(path, play: false);
        }
        else if (File.Exists(path) && MusicPlayer.IsPlaylistFile(path))
        {
            await LoadPlaylistAsync(path);
        }
        else if (File.Exists(path) && Path.GetDirectoryName(Path.GetFullPath(path)) is { } dir)
        {
            bool playable = MusicPlayer.IsSupportedFile(path);
            await LoadFolderAsync(dir, play: playable, startTrack: playable ? path : null);
        }
    }

    public async Task PickFolderAsync()
    {
        string? dir = dialogs.PickFolder(player.LibraryFolder);
        if (dir != null) await LoadFolderAsync(dir, play: false);
    }

    public async Task PickPlaylistAsync()
    {
        string? file = dialogs.PickPlaylistToOpen(PlaylistDialogFolder);
        if (file != null) await LoadPlaylistAsync(file);
    }

    private async Task LoadFolderAsync(string dir, bool play, string? startTrack = null)
    {
        await OfferToSaveAsync();
        if (!await RunAsync("Could not read the folder", () => player.LoadFolderAsync(dir, play, startTrack))) return;

        Opened?.Invoke();
        if (player.TrackCount == 0) Tell("No music files were found in that folder or its subfolders.");
    }

    /// <param name="quiet">On start-up: don't complain about a playlist whose tracks are all gone.</param>
    private async Task LoadPlaylistAsync(string file, bool quiet = false)
    {
        await OfferToSaveAsync();
        if (!await RunAsync("Could not read the playlist", () => player.LoadPlaylistFileAsync(file, play: false))) return;

        Opened?.Invoke();
        if (player.TrackCount == 0 && !quiet)
            Tell("None of the music files in this playlist were found. They may have been moved or deleted, " +
                 "or be on a drive that is not connected.");
    }

    /// <summary>
    /// Shift+drop: adds the dropped folders and music files to the list being played and starts the first of them.
    /// With nothing loaded yet, a single folder or track is opened as usual instead, and starts playing.
    /// </summary>
    public async Task AddAndPlayAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        _openRequested = true;
        if (player.LibraryFolder == null && player.PlaylistFilePath == null && player.TrackCount == 0 && paths.Count == 1)
        {
            string path = paths[0];
            if (Directory.Exists(path)) await LoadFolderAsync(path, play: true);
            else if (Path.GetDirectoryName(Path.GetFullPath(path)) is { } dir) await LoadFolderAsync(dir, play: true, startTrack: path);
            return;
        }

        int added = 0;
        if (!await RunAsync("Could not add the tracks", async () => added = await player.AddAndPlayAsync(paths))) return;

        if (added == 0 && player.CurrentPath == null) Tell("No music files were found in what you dropped.");
    }

    /// <summary>Waits for its turn and runs the load; false if it failed, after telling the user.</summary>
    private async Task<bool> RunAsync(string failure, Func<Task> load)
    {
        await _gate.WaitAsync();
        SetBusy(true);
        try
        {
            await load();
            return true;
        }
        catch (Exception ex)
        {
            dialogs.ShowMessage(AppInfo.Name, failure + ":\n\n" + ex.Message, isError: true);
            return false;
        }
        finally
        {
            SetBusy(false);
            _gate.Release();
        }
    }

    private void SetBusy(bool busy)
    {
        IsBusy = busy;
        IsBusyChanged?.Invoke();
    }

    private void Tell(string message) => dialogs.ShowMessage(AppInfo.Name, message, isError: false);

    // ------------------------------------------------------------------ saving as a playlist

    /// <summary>Where the open/save dialogs start: the playing playlist's folder, else the opened folder.</summary>
    private string? PlaylistDialogFolder =>
        player.PlaylistFilePath is { } p ? Path.GetDirectoryName(p) : player.LibraryFolder;

    /// <summary>
    /// "Save as playlist": the folder (in folder order, so its structure is kept) or the playlist being played
    /// (in its order, without deleted tracks) is written to a new .afpl or .m3u file.
    /// </summary>
    public void PickAndSave()
    {
        string suggested = player.PlaylistFilePath is { } p
            ? Path.GetFileName(p)
            : (player.LibraryFolder is { } f && Path.GetFileName(Path.TrimEndingDirectorySeparator(f)) is { Length: > 0 } name
                ? name : "Playlist") + PlaylistFile.NativeExtension;

        string? file = dialogs.PickPlaylistToSave(PlaylistDialogFolder, suggested);
        if (file != null) Save(file);
    }

    private void Save(string file)
    {
        try
        {
            player.SavePlaylist(file);
        }
        catch (Exception ex)
        {
            dialogs.ShowMessage("Save playlist", "The playlist could not be saved:\n\n" + ex.Message, isError: true);
            return;
        }
        Notice?.Invoke("Saved playlist: " + Path.GetFileName(file));
    }

    /// <summary>
    /// If tracks were deleted from or added to the playing playlist file, asks whether to save the playlist before
    /// something else is opened or the app closes. Not saving is harmless: deleted tracks are skipped when the
    /// playlist is opened again, and added ones are simply not in it.
    /// </summary>
    public async Task OfferToSaveAsync()
    {
        if (!player.IsPlaylistModified || player.PlaylistFilePath is not { } file) return;

        prompts.Pause();
        bool save = await prompts.ConfirmAsync(
            "Save the changes to this playlist?",
            "You added or deleted tracks while playing this playlist, so the playlist file no longer matches " +
            "the list. Save the list as it is now?",
            file, "Save playlist", "Don't save");
        if (save) Save(file);
        // No resume: whatever comes next (another folder or playlist, or closing) stops playback anyway.
    }
}
