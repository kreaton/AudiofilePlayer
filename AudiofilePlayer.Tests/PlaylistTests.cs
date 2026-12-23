using AudiofilePlayer.Core;

namespace AudiofilePlayer.Tests;

public class PlaylistTests
{
    /// <summary>The shuffle is random, so its rules are checked over many rounds.</summary>
    private const int Repeats = 200;

    private const string A1 = @"C:\Music\A\1.mp3", A2 = @"C:\Music\A\2.mp3", B1 = @"C:\Music\B\1.mp3", C1 = @"C:\Music\C\1.mp3";
    private static readonly string[] Four = [A1, A2, B1, C1];

    private static Playlist Create(bool shuffle = false, string? startWith = null, string[]? tracks = null)
    {
        var playlist = new Playlist();
        playlist.SetShuffle(shuffle);
        playlist.SetTracks(tracks ?? Four, startWith);
        return playlist;
    }

    /// <summary>The current track and the ones after it, up to the given number.</summary>
    private static List<string> Play(Playlist playlist, int count)
    {
        var played = new List<string> { playlist.Current! };
        while (played.Count < count) played.Add(playlist.MoveNext()!);
        return played;
    }

    private static void AssertSameTracks(IEnumerable<string> expected, IEnumerable<string> actual) =>
        Assert.Equal(expected.Order(StringComparer.Ordinal), actual.Order(StringComparer.Ordinal));

    // ------------------------------------------------------------------ finding files

    [Theory]
    [InlineData("song.mp3", true)]
    [InlineData("SONG.MP3", true)]
    [InlineData("song.flac", true)]
    [InlineData("song.opus", true)]
    [InlineData("cover.jpg", false)]
    [InlineData("party.m3u", false)]
    [InlineData("mp3", false)]
    public void IsTrackFile_goes_by_the_extension(string file, bool expected) =>
        Assert.Equal(expected, Playlist.IsTrackFile(file));

    [Fact]
    public void Scan_finds_tracks_in_subfolders_sorted_by_folder_then_name()
    {
        using var temp = new TempFolder();
        string b = temp.AddFile(@"B\1.mp3");
        string a2 = temp.AddFile(@"A\2.flac");
        string a1 = temp.AddFile(@"a\1.MP3");
        string top = temp.AddFile("z.wav");
        temp.AddFile(@"A\cover.jpg");

        Assert.Equal([top, a1, a2, b], Playlist.Scan(temp.Root), StringComparer.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------ in order

    [Fact]
    public void Empty_playlist_has_no_current_track()
    {
        var playlist = Create(tracks: []);

        Assert.Null(playlist.Current);
        Assert.Null(playlist.MoveNext());
        Assert.Null(playlist.MovePrevious());
        Assert.Null(playlist.RemoveCurrentAndAdvance());
    }

    [Fact]
    public void In_order_plays_the_list_and_wraps_both_ways()
    {
        var playlist = Create();

        Assert.Equal([A1, A2, B1, C1, A1], Play(playlist, 5));
        Assert.Equal(C1, playlist.MovePrevious());
    }

    [Fact]
    public void SetTracks_starts_with_the_requested_track_or_else_the_first()
    {
        Assert.Equal(B1, Create(startWith: B1).Current);
        Assert.Equal(A1, Create(startWith: @"C:\Music\missing.mp3").Current);
    }

    [Fact]
    public void MoveTo_continues_from_the_chosen_track()
    {
        var playlist = Create();

        Assert.True(playlist.MoveTo(B1));
        Assert.Equal([B1, C1], Play(playlist, 2));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MoveTo_an_unknown_track_changes_nothing(bool shuffle)
    {
        var playlist = Create(shuffle);
        string? before = playlist.Current;

        Assert.False(playlist.MoveTo(@"C:\Music\missing.mp3"));
        Assert.Equal(before, playlist.Current);
    }

    // ------------------------------------------------------------------ shuffle

    [Fact]
    public void Shuffle_plays_every_track_once_per_round_and_never_the_same_twice_in_a_row()
    {
        var playlist = Create(shuffle: true);
        string? last = null;
        for (int round = 0; round < Repeats; round++)
        {
            if (round > 0) playlist.MoveNext();
            Assert.NotEqual(last, playlist.Current);

            List<string> played = Play(playlist, Four.Length);
            AssertSameTracks(Four, played);
            last = played[^1];
        }
    }

    [Fact]
    public void Shuffle_uses_different_orders()
    {
        var playlist = Create(shuffle: true, tracks: [.. Enumerable.Range(1, 20).Select(i => $@"C:\Music\{i:00}.mp3")]);

        List<string> first = Play(playlist, 20);
        playlist.MoveNext();

        Assert.NotEqual(first, Play(playlist, 20));      // equal by chance: 1 in 20!
    }

    [Fact]
    public void Shuffle_starts_with_the_requested_track()
    {
        for (int i = 0; i < Repeats; i++)
        {
            var playlist = Create(shuffle: true, startWith: B1);
            Assert.Equal(B1, playlist.Current);
            AssertSameTracks(Four, Play(playlist, Four.Length));
        }
    }

    [Fact]
    public void Switching_shuffle_keeps_the_current_track()
    {
        for (int i = 0; i < Repeats; i++)
        {
            var playlist = Create(startWith: B1);

            playlist.SetShuffle(true);
            Assert.Equal(B1, playlist.Current);

            playlist.SetShuffle(false);
            Assert.Equal([B1, C1, A1], Play(playlist, 3));
        }
    }

    [Fact]
    public void Previous_in_shuffle_goes_back_and_stops_at_the_first_track_of_the_round()
    {
        var playlist = Create(shuffle: true);
        List<string> played = Play(playlist, 2);

        Assert.Equal(played[0], playlist.MovePrevious());
        Assert.Equal(played[0], playlist.MovePrevious());
    }

    [Fact]
    public void MoveTo_in_shuffle_keeps_the_rest_of_the_round()
    {
        for (int i = 0; i < Repeats; i++)
        {
            var playlist = Create(shuffle: true, startWith: A1);

            Assert.True(playlist.MoveTo(C1));
            Assert.Equal(C1, playlist.Current);
            AssertSameTracks([C1, A2, B1], Play(playlist, 3));
        }
    }

    [Fact]
    public void MoveTo_an_already_played_track_in_shuffle_does_not_skip_any()
    {
        for (int i = 0; i < Repeats; i++)
        {
            var playlist = Create(shuffle: true, startWith: A1);
            string second = playlist.MoveNext()!;

            Assert.True(playlist.MoveTo(A1));
            AssertSameTracks(Four.Except([second]), Play(playlist, 3));
        }
    }

    // ------------------------------------------------------------------ adding

    [Fact]
    public void AddTracks_in_order_appends_the_new_ones_and_goes_to_the_first()
    {
        const string New1 = @"D:\x.mp3", New2 = @"D:\a.mp3";
        var playlist = Create();

        Assert.Equal([New1, New2], playlist.AddTracks([New1, New2]));
        Assert.Equal([.. Four, New1, New2], playlist.Tracks);
        Assert.Equal([New1, New2, A1], Play(playlist, 3));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AddTracks_does_not_add_a_track_twice_but_goes_to_it(bool shuffle)
    {
        var playlist = Create(shuffle);

        Assert.Empty(playlist.AddTracks([B1.ToUpperInvariant()]));
        Assert.Equal(Four, playlist.Tracks);
        Assert.Equal(B1, playlist.Current);
    }

    [Fact]
    public void AddTracks_in_shuffle_plays_the_new_ones_next_then_the_rest_of_the_round()
    {
        const string New1 = @"D:\1.mp3", New2 = @"D:\2.mp3", New3 = @"D:\3.mp3";
        for (int i = 0; i < Repeats; i++)
        {
            var playlist = Create(shuffle: true, startWith: A1);

            playlist.AddTracks([New1, New2, New3]);
            List<string> played = Play(playlist, 6);

            Assert.Equal(New1, played[0]);
            AssertSameTracks([New2, New3], played[1..3]);
            AssertSameTracks([A2, B1, C1], played[3..]);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AddTracks_to_an_empty_playlist_goes_to_the_first(bool shuffle)
    {
        for (int i = 0; i < Repeats; i++)
        {
            var playlist = Create(shuffle, tracks: []);
            Assert.Equal(Four, playlist.AddTracks(Four));
            Assert.Equal(A1, playlist.Current);
        }
    }

    [Fact]
    public void AddTracks_with_nothing_changes_nothing()
    {
        var playlist = Create(startWith: B1);

        Assert.Empty(playlist.AddTracks([]));
        Assert.Equal(B1, playlist.Current);
    }

    // ------------------------------------------------------------------ removing (after a delete)

    [Fact]
    public void Removing_the_current_track_goes_to_the_next_and_wraps_at_the_end()
    {
        var playlist = Create(startWith: B1);

        Assert.Equal(C1, playlist.RemoveCurrentAndAdvance());
        Assert.Equal(A1, playlist.RemoveCurrentAndAdvance());
        Assert.Equal([A1, A2], playlist.Tracks);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Removing_every_track_leaves_an_empty_playlist(bool shuffle)
    {
        var playlist = Create(shuffle);
        for (int left = Four.Length; left > 0; left--)
        {
            string removed = playlist.Current!;
            string? next = playlist.RemoveCurrentAndAdvance();

            Assert.Equal(left - 1, playlist.Count);
            Assert.DoesNotContain(removed, playlist.Tracks);
            Assert.Equal(playlist.Current, next);
        }
        Assert.Null(playlist.Current);
    }

    [Fact]
    public void Removing_a_track_in_shuffle_keeps_the_rest_of_the_round()
    {
        for (int i = 0; i < Repeats; i++)
        {
            var playlist = Create(shuffle: true, startWith: A1);
            playlist.RemoveCurrentAndAdvance();
            AssertSameTracks([A2, B1, C1], Play(playlist, 3));
        }
    }

    [Fact]
    public void Removing_a_folder_takes_its_subfolders_but_not_a_folder_with_a_similar_name()
    {
        const string Sub = @"C:\Music\A\Disc 2\1.mp3", Similar = @"C:\Music\A side\1.mp3";
        var playlist = Create(tracks: [A1, Sub, Similar, B1]);

        Assert.Equal(2, playlist.CountUnder(@"c:\music\a"));
        Assert.Equal(Similar, playlist.RemoveDirectoryAndAdvance(@"c:\music\a"));
        Assert.Equal([Similar, B1], playlist.Tracks);
    }

    [Fact]
    public void Removing_a_folder_goes_to_the_next_track_outside_it_and_wraps_at_the_end()
    {
        Assert.Equal(B1, Create(startWith: A1).RemoveDirectoryAndAdvance(@"C:\Music\A"));
        Assert.Equal(A1, Create(startWith: C1).RemoveDirectoryAndAdvance(@"C:\Music\C"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Removing_the_folder_of_every_track_leaves_an_empty_playlist(bool shuffle)
    {
        var playlist = Create(shuffle);

        Assert.Null(playlist.RemoveDirectoryAndAdvance(@"C:\Music"));
        Assert.Equal(0, playlist.Count);
        Assert.Null(playlist.Current);
    }

    [Fact]
    public void Removing_a_folder_in_shuffle_never_leaves_one_of_its_tracks_to_play()
    {
        for (int i = 0; i < Repeats; i++)
        {
            var playlist = Create(shuffle: true, startWith: A1);
            playlist.RemoveDirectoryAndAdvance(@"C:\Music\A");
            AssertSameTracks([B1, C1], Play(playlist, 2));
        }
    }
}
