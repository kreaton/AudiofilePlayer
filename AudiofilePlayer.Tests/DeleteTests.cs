using AudiofilePlayer.Core;

namespace AudiofilePlayer.Tests;

/// <summary>What deleting the current track or its folder may and may not remove, and what plays afterwards.</summary>
public sealed class DeleteTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly SilentEngine _engine = new();
    private readonly RecordingRemover _remover = new();
    private readonly ManualContext _uiThread = new();
    private readonly MusicPlayer _player;
    private readonly List<string> _notices = [];

    public DeleteTests()
    {
        SynchronizationContext? before = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(_uiThread);      // the player captures it when it is created
        try { _player = new MusicPlayer(_engine, _remover); }
        finally { SynchronizationContext.SetSynchronizationContext(before); }
        _player.Notice += (_, notice) => _notices.Add(notice);
    }

    public void Dispose()
    {
        _player.Dispose();
        _remover.Failure = null;
        _temp.Dispose();
    }

    private string Library => _temp.PathOf("Music");

    /// <summary>Creates the files in the library folder, opens it and plays <paramref name="start"/> (default: the first track).</summary>
    private async Task PlayLibrary(string[] files, string? start = null)
    {
        foreach (string f in files) _temp.AddFile(Path.Combine("Music", f));
        await _player.LoadFolderAsync(Library, play: true, start == null ? null : InLibrary(start));
    }

    private async Task PlayPlaylist(params string[] files)
    {
        string playlist = _temp.PathOf("list.m3u8");
        File.WriteAllLines(playlist, files.Select(f => _temp.AddFile(Path.Combine("Music", f))));
        await _player.LoadPlaylistFileAsync(playlist, play: true);
    }

    private string InLibrary(string relative) => Path.Combine(Library, relative);

    private string? Current => _player.CurrentPath is { } p ? Path.GetRelativePath(Library, p) : null;

    private string[] FilesLeft() => Directory.GetFiles(Library, "*", SearchOption.AllDirectories)
        .Select(f => Path.GetRelativePath(Library, f)).Order(StringComparer.Ordinal).ToArray();

    // ------------------------------------------------------------------ the current track

    [Fact]
    public async Task Deleting_a_track_removes_only_that_file_and_plays_the_next()
    {
        await PlayLibrary(["1.mp3", "2.mp3", "2.jpg", "3.mp3"], start: "2.mp3");

        _player.DeleteCurrentTrack(InLibrary("2.mp3"));

        Assert.Equal(["1.mp3", "2.jpg", "3.mp3"], FilesLeft());
        Assert.Equal("3.mp3", Current);
        Assert.Equal(2, _player.TrackCount);
        Assert.Equal(PlayerState.Playing, _player.State);
        Assert.Equal(["Deleted: 2.mp3"], _notices);
    }

    [Fact]
    public async Task Deleting_uses_the_recycle_bin_unless_told_otherwise()
    {
        await PlayLibrary([@"A\1.mp3", @"A\2.mp3", @"B\1.mp3", @"C\1.mp3"]);

        _player.DeleteCurrentTrack(InLibrary(@"A\1.mp3"));
        _player.DeleteCurrentTrack(InLibrary(@"A\2.mp3"), useRecycleBin: false);
        _player.DeleteCurrentDirectory(InLibrary("B"));
        _player.DeleteCurrentDirectory(InLibrary("C"), useRecycleBin: false);

        Assert.Equal(
            [(InLibrary(@"A\1.mp3"), true), (InLibrary(@"A\2.mp3"), false), (InLibrary("B"), true), (InLibrary("C"), false)],
            _remover.Deleted);
    }

    [Fact]
    public async Task A_track_is_not_deleted_when_another_one_was_confirmed()
    {
        await PlayLibrary(["1.mp3", "2.mp3"]);
        string confirmed = _player.CurrentPath!;
        _engine.EndTrack();
        _uiThread.RunPosted();
        Assert.Equal("2.mp3", Current);

        Assert.Throws<InvalidOperationException>(() => _player.DeleteCurrentTrack(confirmed));

        Assert.Empty(_remover.Deleted);
        Assert.Equal("2.mp3", Current);
        Assert.Equal(PlayerState.Playing, _player.State);
        Assert.NotNull(_engine.Current);
    }

    [Fact]
    public async Task A_paused_track_stays_current_when_it_ends_so_it_can_still_be_deleted()
    {
        await PlayLibrary(["1.mp3", "2.mp3", "3.mp3"]);
        _player.Pause();
        _engine.EndTrack();
        _uiThread.RunPosted();
        Assert.Equal("1.mp3", Current);

        _player.DeleteCurrentTrack(InLibrary("1.mp3"));

        Assert.Equal("2.mp3", Current);
        Assert.False(_engine.IsPaused);
        _player.Pause();
        _player.Play();
        Assert.Equal("2.mp3", Current);      // the end of the deleted track is forgotten
    }

    [Fact]
    public async Task The_end_of_a_deleted_track_does_not_skip_the_next_one()
    {
        await PlayLibrary(["1.mp3", "2.mp3", "3.mp3"]);
        _engine.EndTrack();                   // still on its way to the UI thread

        _player.DeleteCurrentTrack(InLibrary("1.mp3"));
        _uiThread.RunPosted();

        Assert.Equal("2.mp3", Current);
    }

    [Fact]
    public async Task Deleting_the_last_track_leaves_an_empty_stopped_player()
    {
        await PlayLibrary(["1.mp3"]);

        _player.DeleteCurrentTrack(InLibrary("1.mp3"));

        Assert.Null(_player.CurrentPath);
        Assert.Equal(PlayerState.Stopped, _player.State);
        Assert.Equal(["Deleted: 1.mp3 - no tracks left"], _notices);
        Assert.Throws<InvalidOperationException>(() => _player.DeleteCurrentTrack(InLibrary("1.mp3")));
        Assert.Throws<InvalidOperationException>(() => _player.DeleteCurrentDirectory(Library));
    }

    [Fact]
    public async Task A_track_that_cannot_be_deleted_stays_in_the_list_and_can_be_played_again()
    {
        await PlayLibrary(["1.mp3", "2.mp3"]);
        _remover.Failure = new IOException("in use");
        bool refreshed = false;
        _player.StateChanged += (_, _) => refreshed = _player.State == PlayerState.Stopped;

        Assert.Same(_remover.Failure, Assert.Throws<IOException>(() => _player.DeleteCurrentTrack(InLibrary("1.mp3"))));

        Assert.True(refreshed);
        Assert.Equal(PlayerState.Stopped, _player.State);
        Assert.Equal(2, _player.TrackCount);
        Assert.Empty(_notices);
        _player.Play();
        Assert.Equal("1.mp3", Current);
        Assert.Equal(PlayerState.Playing, _player.State);
    }

    [Fact]
    public async Task An_unreadable_next_track_is_skipped_but_not_deleted()
    {
        _engine.Unreadable.Add("2.mp3");
        await PlayLibrary(["1.mp3", "2.mp3", "3.mp3"]);

        _player.DeleteCurrentTrack(InLibrary("1.mp3"));

        Assert.Equal("3.mp3", Current);
        Assert.Equal(["2.mp3", "3.mp3"], FilesLeft());
        Assert.Equal(["Deleted: 1.mp3; Skipped unreadable file: 2.mp3"], _notices);
    }

    // ------------------------------------------------------------------ the current folder

    [Fact]
    public async Task Deleting_a_folder_removes_everything_in_it_and_plays_the_next_folder()
    {
        await PlayLibrary([@"Album\1.mp3", @"Album\2.mp3", @"Album\cover.jpg", @"Album\CD 2\3.mp3", @"Album 2\4.mp3", "0.mp3"],
            start: @"Album\1.mp3");

        _player.DeleteCurrentDirectory(InLibrary("Album"));

        Assert.Equal(["0.mp3", @"Album 2\4.mp3"], FilesLeft());
        Assert.False(Directory.Exists(InLibrary("Album")));
        Assert.Equal(@"Album 2\4.mp3", Current);
        Assert.Equal(2, _player.TrackCount);
        Assert.Equal(PlayerState.Playing, _player.State);
        Assert.Equal(["Deleted folder: Album"], _notices);
    }

    [Fact]
    public async Task The_opened_folder_itself_is_never_deleted()
    {
        _temp.AddFile(@"Music\1.mp3");
        _temp.AddFile(@"Music\Album\2.mp3");
        await _player.LoadFolderAsync(Library.ToUpperInvariant() + @"\", play: true);
        string shown = _player.GetCurrentDirectoryDeletionPreview().FolderPath;

        Assert.False(_player.CanDeleteCurrentDirectory);
        Assert.Throws<InvalidOperationException>(() => _player.DeleteCurrentDirectory(shown));
        Assert.Empty(_remover.Deleted);
        Assert.Equal(PlayerState.Playing, _player.State);

        _player.Next();
        Assert.True(_player.CanDeleteCurrentDirectory);
    }

    [Fact]
    public async Task A_folder_outside_the_opened_one_is_never_deleted()
    {
        await PlayLibrary([@"Album\1.mp3"]);
        string dropped = _temp.AddFile(@"Music 2\Album\2.mp3");      // "Music 2" starts with "Music" but is not inside it
        await _player.AddAndPlayAsync([dropped]);
        Assert.Equal(dropped, _player.CurrentPath);

        Assert.False(_player.CanDeleteCurrentDirectory);
        Assert.Throws<InvalidOperationException>(() => _player.DeleteCurrentDirectory(Path.GetDirectoryName(dropped)!));
        Assert.Empty(_remover.Deleted);
    }

    [Fact]
    public async Task A_folder_is_not_deleted_when_another_one_was_confirmed()
    {
        await PlayLibrary([@"A\1.mp3", @"A\2.mp3", @"B\3.mp3"]);
        _player.Next();
        _player.Next();

        Assert.Throws<InvalidOperationException>(() => _player.DeleteCurrentDirectory(InLibrary("A")));

        Assert.Empty(_remover.Deleted);
        Assert.Equal(@"B\3.mp3", Current);
        Assert.Equal(PlayerState.Playing, _player.State);
    }

    [Fact]
    public async Task A_folder_that_cannot_be_deleted_keeps_its_tracks_in_the_list()
    {
        await PlayLibrary([@"A\1.mp3", @"B\2.mp3"]);
        _remover.Failure = new IOException("in use");

        Assert.Throws<IOException>(() => _player.DeleteCurrentDirectory(InLibrary("A")));

        Assert.Equal(@"A\1.mp3", Current);
        Assert.Equal(2, _player.TrackCount);
        Assert.Equal(PlayerState.Stopped, _player.State);
        Assert.Empty(_notices);
    }

    [Fact]
    public async Task The_preview_counts_everything_the_folder_holds()
    {
        await PlayLibrary([@"Album\1.mp3", @"Album\CD 2\2.mp3", @"Album\cover.jpg", @"Album 2\3.mp3"], start: @"Album\1.mp3");
        File.WriteAllBytes(InLibrary(@"Album\cover.jpg"), new byte[1000]);
        string hidden = _temp.AddFile(@"Music\Album\CD 2\desktop.ini");
        File.WriteAllBytes(hidden, new byte[24]);
        File.SetAttributes(hidden, FileAttributes.Hidden | FileAttributes.System);

        Assert.Equal(new DirectoryDeletionPreview(InLibrary("Album"), FileCount: 4, TrackCount: 2, TotalBytes: 1024),
            _player.GetCurrentDirectoryDeletionPreview());
    }

    // ------------------------------------------------------------------ while a playlist file is playing

    [Fact]
    public async Task Deleting_a_playlist_track_marks_the_playlist_changed_but_leaves_its_file_alone()
    {
        await PlayPlaylist("1.mp3", "2.mp3");
        string saved = File.ReadAllText(_player.PlaylistFilePath!);

        _remover.Failure = new IOException("in use");
        Assert.Throws<IOException>(() => _player.DeleteCurrentTrack(InLibrary("1.mp3")));
        Assert.False(_player.IsPlaylistModified);

        _remover.Failure = null;
        _player.DeleteCurrentTrack(InLibrary("1.mp3"));
        Assert.True(_player.IsPlaylistModified);
        Assert.Equal("2.mp3", Current);
        Assert.Equal(saved, File.ReadAllText(_player.PlaylistFilePath!));
    }

    [Fact]
    public async Task No_folder_is_deleted_while_a_playlist_is_playing()
    {
        await PlayLibrary([@"Album\1.mp3"]);
        Assert.True(_player.CanDeleteCurrentDirectory);
        string playlist = _temp.PathOf("list.afpl");
        _player.SavePlaylist(playlist);
        await _player.LoadPlaylistFileAsync(playlist, play: true);
        Assert.Equal(@"Album\1.mp3", Current);

        Assert.False(_player.CanDeleteCurrentDirectory);
        Assert.Throws<InvalidOperationException>(() => _player.DeleteCurrentDirectory(InLibrary("Album")));
        Assert.Empty(_remover.Deleted);
    }
}
