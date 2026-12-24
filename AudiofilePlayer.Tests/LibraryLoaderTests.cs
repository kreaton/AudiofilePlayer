using AudiofilePlayer.Core;
using AudiofilePlayer.Wpf;

namespace AudiofilePlayer.Tests;

/// <summary>Opening folders and playlist files, adding dropped tracks, and saving the list as a playlist.</summary>
public sealed class LibraryLoaderTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly MusicPlayer _player;
    private readonly Prompts _prompts;
    private readonly LibraryLoader _loader;
    private readonly List<string> _notices = [];
    private int _opened;

    public LibraryLoaderTests()
    {
        SynchronizationContext? before = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new ManualContext());   // the player captures it when it is created
        try { _player = new MusicPlayer(new SilentEngine(), new RecordingRemover()); }
        finally { SynchronizationContext.SetSynchronizationContext(before); }
        _prompts = new Prompts(_player, _dialogs);
        _loader = new LibraryLoader(_player, _dialogs, _prompts);
        _loader.Notice += _notices.Add;
        _loader.Opened += () => _opened++;
    }

    public void Dispose()
    {
        _player.Dispose();
        _temp.Dispose();
    }

    private string Library => _temp.PathOf("Music");

    private string AddTrack(string name) => _temp.AddFile(Path.Combine("Music", name));

    private string AddPlaylist(string name, params string[] tracks)
    {
        string file = _temp.PathOf(name);
        File.WriteAllLines(file, tracks);
        return file;
    }

    /// <summary>Plays a playlist of 1.mp3 and 2.mp3 and deletes 1.mp3, so the playlist file no longer matches.</summary>
    private async Task<string> PlayModifiedPlaylist()
    {
        string file = AddPlaylist("list.m3u8", AddTrack("1.mp3"), AddTrack("2.mp3"));
        await _loader.OpenAsync(file);
        _player.Play();
        _player.DeleteCurrentTrack(_player.CurrentPath!, useRecycleBin: false);
        Assert.True(_player.IsPlaylistModified);
        Assert.Equal(PlayerState.Playing, _player.State);
        return file;
    }

    // ------------------------------------------------------------------ opening

    [Fact]
    public async Task Opening_a_folder_does_not_start_playing()
    {
        string first = AddTrack("1.mp3");

        await _loader.OpenAsync(Library);

        Assert.Equal((Library, first, PlayerState.Stopped), (_player.LibraryFolder, _player.CurrentPath, _player.State));
        Assert.Equal(1, _opened);
        Assert.Empty(_dialogs.Told);
    }

    [Fact]
    public async Task Opening_a_playlist_does_not_start_playing()
    {
        string file = AddPlaylist("list.m3u8", AddTrack("2.mp3"), AddTrack("1.mp3"));

        await _loader.OpenAsync(file);

        Assert.Equal((file, 2, PlayerState.Stopped), (_player.PlaylistFilePath, _player.TrackCount, _player.State));
        Assert.Equal("2.mp3", Path.GetFileName(_player.CurrentPath));
        Assert.Equal(1, _opened);
    }

    [Fact]
    public async Task Opening_a_track_plays_it_in_its_folder()
    {
        AddTrack("1.mp3");
        string second = AddTrack("2.mp3");

        await _loader.OpenAsync(second);

        Assert.Equal((Library, second, PlayerState.Playing), (_player.LibraryFolder, _player.CurrentPath, _player.State));
        Assert.Equal(2, _player.TrackCount);
    }

    [Fact]
    public async Task Opening_another_kind_of_file_opens_its_folder_without_playing()
    {
        AddTrack("1.mp3");

        await _loader.OpenAsync(AddTrack("cover.jpg"));

        Assert.Equal((Library, PlayerState.Stopped), (_player.LibraryFolder, _player.State));
    }

    [Fact]
    public async Task Opening_something_that_is_gone_changes_nothing()
    {
        await _loader.OpenAsync(_temp.PathOf("gone"));

        Assert.Equal(0, _opened);
        Assert.Empty(_dialogs.Told);
    }

    [Fact]
    public async Task A_folder_without_music_is_opened_first_and_then_reported()
    {
        _loader.Opened += () => Assert.Empty(_dialogs.Told);

        await _loader.OpenAsync(Directory.CreateDirectory(Library).FullName);

        Assert.Equal(1, _opened);
        Assert.StartsWith("No music files were found in that folder", Assert.Single(_dialogs.Told).Message);
    }

    [Fact]
    public async Task A_playlist_whose_tracks_are_gone_is_reported()
    {
        await _loader.OpenAsync(AddPlaylist("list.m3u8", _temp.PathOf("gone.mp3")));

        Assert.StartsWith("None of the music files in this playlist", Assert.Single(_dialogs.Told).Message);
    }

    [Fact]
    public async Task An_unreadable_playlist_is_an_error_and_leaves_the_list_as_it_was()
    {
        AddTrack("1.mp3");
        await _loader.OpenAsync(Library);

        await _loader.OpenAsync(AddPlaylist("broken.afpl", "not json"));

        var (message, isError) = Assert.Single(_dialogs.Told);
        Assert.StartsWith("Could not read the playlist:", message);
        Assert.True(isError);
        Assert.Equal((Library, 1), (_player.LibraryFolder, _opened));
        Assert.False(_loader.IsBusy);
    }

    [Fact]
    public async Task After_a_failure_the_next_thing_can_be_opened()
    {
        AddTrack("1.mp3");
        await _loader.OpenAsync(AddPlaylist("broken.afpl", "not json"));

        await _loader.OpenAsync(Library).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(Library, _player.LibraryFolder);
    }

    [Fact]
    public async Task It_is_busy_only_while_loading()
    {
        AddTrack("1.mp3");
        var busy = new List<bool>();
        _loader.IsBusyChanged += () => busy.Add(_loader.IsBusy);
        _loader.Opened += () => Assert.False(_loader.IsBusy);

        await _loader.OpenAsync(Library);

        Assert.Equal([true, false], busy);
    }

    [Fact]
    public async Task Things_opened_at_the_same_time_are_loaded_one_by_one_in_order()
    {
        AddTrack("1.mp3");
        string playlist = AddPlaylist("list.m3u8", AddTrack("2.mp3"));
        var busy = new List<bool>();
        _loader.IsBusyChanged += () => busy.Add(_loader.IsBusy);

        await Task.WhenAll(_loader.OpenAsync(Library), _loader.OpenAsync(playlist)).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal([true, false, true, false], busy);
        Assert.Equal(playlist, _player.PlaylistFilePath);
    }

    [Fact]
    public async Task Cancelling_the_open_dialogs_changes_nothing()
    {
        AddTrack("1.mp3");
        await _loader.OpenAsync(Library);

        await _loader.PickFolderAsync();
        await _loader.PickPlaylistAsync();

        Assert.Equal(1, _opened);
        Assert.Equal(Library, _dialogs.InitialFolder);
    }

    // ------------------------------------------------------------------ on start-up

    [Fact]
    public async Task Start_prefers_the_command_line_then_the_playlist_then_the_folder()
    {
        string track = AddTrack("1.mp3");
        string playlist = AddPlaylist("list.m3u8", track);

        await _loader.OpenAtStartAsync(null, _temp.PathOf("gone.m3u8"), Library);
        Assert.Equal(Library, _player.LibraryFolder);

        await _loader.OpenAtStartAsync(null, playlist, Library);
        Assert.Equal((playlist, PlayerState.Stopped), (_player.PlaylistFilePath, _player.State));

        await _loader.OpenAtStartAsync(track, playlist, null);
        Assert.Equal((Library, PlayerState.Playing), (_player.LibraryFolder, _player.State));
    }

    [Fact]
    public async Task Start_with_nothing_to_open_is_quiet()
    {
        await _loader.OpenAtStartAsync(null, null, null);
        await _loader.OpenAtStartAsync(null, "", _temp.PathOf("gone"));

        Assert.Equal(0, _opened);
        Assert.Empty(_dialogs.Told);
    }

    [Fact]
    public async Task Start_does_not_complain_about_a_playlist_whose_tracks_are_gone()
    {
        await _loader.OpenAtStartAsync(null, AddPlaylist("list.m3u8", _temp.PathOf("gone.mp3")), null);

        Assert.Equal(1, _opened);
        Assert.Empty(_dialogs.Told);
    }

    [Fact]
    public async Task Something_dropped_before_start_up_is_done_wins()
    {
        string playlist = AddPlaylist("list.m3u8", AddTrack("1.mp3"));
        await _loader.OpenAsync(playlist);

        await _loader.OpenAtStartAsync(null, null, Library);

        Assert.Equal(playlist, _player.PlaylistFilePath);
    }

    // ------------------------------------------------------------------ adding

    [Fact]
    public async Task Adding_plays_the_new_track_and_keeps_the_list()
    {
        AddTrack("1.mp3");
        await _loader.OpenAsync(Library);
        string extra = _temp.AddFile("extra.mp3");

        await _loader.AddAndPlayAsync([extra]);

        Assert.Equal((2, extra, PlayerState.Playing), (_player.TrackCount, _player.CurrentPath, _player.State));
        Assert.Equal(1, _opened);
    }

    [Fact]
    public async Task Adding_to_nothing_opens_the_folder_and_plays()
    {
        AddTrack("1.mp3");
        string second = AddTrack("2.mp3");

        await _loader.AddAndPlayAsync([second]);

        Assert.Equal((Library, second, PlayerState.Playing), (_player.LibraryFolder, _player.CurrentPath, _player.State));
    }

    [Fact]
    public async Task Adding_a_folder_without_music_is_reported_only_when_nothing_is_loaded()
    {
        string empty = Directory.CreateDirectory(_temp.PathOf("Empty")).FullName;
        await _loader.AddAndPlayAsync([empty, empty]);
        Assert.StartsWith("No music files were found in what you dropped", Assert.Single(_dialogs.Told).Message);

        AddTrack("1.mp3");
        await _loader.OpenAsync(Library);
        await _loader.AddAndPlayAsync([empty]);
        Assert.Single(_dialogs.Told);
    }

    // ------------------------------------------------------------------ saving

    [Fact]
    public async Task Saving_a_folder_suggests_its_name_and_writes_its_tracks()
    {
        string track = AddTrack("1.mp3");
        await _loader.OpenAsync(Library);
        _dialogs.PlaylistToSave = _temp.PathOf("saved.afpl");

        _loader.PickAndSave();

        Assert.Equal((Library, "Music.afpl"), (_dialogs.InitialFolder, _dialogs.SuggestedName));
        Assert.Equal([track], PlaylistFile.Read(_temp.PathOf("saved.afpl")).Tracks);
        Assert.Equal(["Saved playlist: saved.afpl"], _notices);
    }

    [Fact]
    public async Task Saving_a_playlist_suggests_its_own_name_and_folder()
    {
        await _loader.OpenAsync(AddPlaylist("list.m3u8", AddTrack("1.mp3")));

        _loader.PickAndSave();      // and cancel

        Assert.Equal((_temp.Root, "list.m3u8"), (_dialogs.InitialFolder, _dialogs.SuggestedName));
        Assert.Empty(_notices);
    }

    [Fact]
    public async Task A_playlist_that_cannot_be_saved_is_an_error()
    {
        AddTrack("1.mp3");
        await _loader.OpenAsync(Library);
        _dialogs.PlaylistToSave = Directory.CreateDirectory(_temp.PathOf("in the way.afpl")).FullName;

        _loader.PickAndSave();

        Assert.True(Assert.Single(_dialogs.Told).IsError);
        Assert.Empty(_notices);
    }

    // ------------------------------------------------------------------ unsaved changes

    [Fact]
    public async Task An_unchanged_playlist_is_not_asked_about()
    {
        await _loader.OpenAsync(AddPlaylist("list.m3u8", AddTrack("1.mp3")));

        await _loader.OpenAsync(Library);

        Assert.Empty(_dialogs.Asked);
    }

    [Fact]
    public async Task Yes_saves_the_changed_playlist_before_opening_the_next_thing()
    {
        string file = await PlayModifiedPlaylist();
        _dialogs.Answer = Task.FromResult(true);

        await _loader.OpenAsync(Library);

        Assert.Single(_dialogs.Asked);
        Assert.Equal(1, File.ReadLines(file).Count(l => l.EndsWith(".mp3")));
        Assert.Equal(Library, _player.LibraryFolder);
    }

    [Fact]
    public async Task No_leaves_the_playlist_file_alone_and_opens_the_next_thing()
    {
        string file = await PlayModifiedPlaylist();
        string before = File.ReadAllText(file);

        await _loader.OpenAsync(Library);

        Assert.Single(_dialogs.Asked);
        Assert.Equal(before, File.ReadAllText(file));
        Assert.Equal(Library, _player.LibraryFolder);
    }

    [Fact]
    public async Task Nothing_moves_while_the_question_is_open()
    {
        string file = await PlayModifiedPlaylist();
        var answer = new TaskCompletionSource<bool>();
        _dialogs.Answer = answer.Task;

        Task opening = _loader.OpenAsync(Library);

        Assert.True(_prompts.IsOpen);
        Assert.False(_loader.IsBusy);
        Assert.Equal((file, PlayerState.Paused), (_player.PlaylistFilePath, _player.State));

        answer.SetResult(false);
        await opening;
        Assert.False(_prompts.IsOpen);
        Assert.Equal(Library, _player.LibraryFolder);
    }

    // ------------------------------------------------------------------ prompts in general

    [Fact]
    public async Task Cancelling_plays_on_unless_another_question_is_open()
    {
        await _loader.OpenAsync(AddTrack("1.mp3"));
        bool wasPlaying = _prompts.Pause();
        Assert.Equal((true, PlayerState.Paused), (wasPlaying, _player.State));

        var answer = new TaskCompletionSource<bool>();
        _dialogs.Answer = answer.Task;
        Task<bool> other = _prompts.ConfirmAsync("Other?", "", "", "Yes");
        _prompts.Resume(wasPlaying);
        Assert.Equal(PlayerState.Paused, _player.State);

        answer.SetResult(false);
        await other;
        _prompts.Resume(wasPlaying);
        Assert.Equal(PlayerState.Playing, _player.State);
    }

    [Fact]
    public async Task Cancelling_does_not_start_music_that_was_paused()
    {
        AddTrack("1.mp3");
        await _loader.OpenAsync(Library);

        _prompts.Resume(_prompts.Pause());

        Assert.Equal(PlayerState.Stopped, _player.State);
    }
}
