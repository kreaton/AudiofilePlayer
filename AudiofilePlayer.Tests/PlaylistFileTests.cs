using System.Text;
using System.Text.Json;
using AudiofilePlayer.Core;

namespace AudiofilePlayer.Tests;

public sealed class PlaylistFileTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private string WriteText(string name, string text, Encoding? encoding = null)
    {
        string path = _temp.PathOf(name);
        File.WriteAllText(path, text, encoding ?? new UTF8Encoding(false));
        return path;
    }

    private static string Json(string path) => JsonSerializer.Serialize(path);

    // ------------------------------------------------------------------ file types

    [Theory]
    [InlineData("party.afpl", true)]
    [InlineData("party.m3u", true)]
    [InlineData("PARTY.M3U8", true)]
    [InlineData("song.mp3", false)]
    [InlineData("party", false)]
    public void IsPlaylistFile_goes_by_the_extension(string file, bool expected) =>
        Assert.Equal(expected, PlaylistFile.IsPlaylistFile(file));

    // ------------------------------------------------------------------ writing and reading back

    [Theory]
    [InlineData("list.afpl")]
    [InlineData("list.m3u")]
    [InlineData("list.m3u8")]
    public void Saved_playlist_reads_back_in_the_same_order(string name)
    {
        string[] tracks = [_temp.AddFile(@"B\Blåbærgrød é.mp3"), _temp.AddFile(@"A\1.flac"), _temp.AddFile("東京.ogg")];
        string file = _temp.PathOf(name);

        PlaylistFile.Write(file, tracks);
        PlaylistFileContents contents = PlaylistFile.Read(file);

        Assert.Equal(tracks, contents.Tracks);
        Assert.Equal(0, contents.MissingCount);
        Assert.Equal(0, contents.UnsupportedCount);
    }

    [Theory]
    [InlineData("list.afpl")]
    [InlineData("list.m3u8")]
    public void Playlist_still_works_when_moved_together_with_the_music(string name)
    {
        string track = _temp.AddFile(@"Old\Music\1.mp3");
        PlaylistFile.Write(_temp.PathOf(@"Old\" + name), [track]);

        Directory.Move(_temp.PathOf("Old"), _temp.PathOf("New"));

        Assert.Equal([_temp.PathOf(@"New\Music\1.mp3")], PlaylistFile.Read(_temp.PathOf(@"New\" + name)).Tracks);
    }

    [Fact]
    public void Afpl_still_works_when_only_the_playlist_is_moved()
    {
        string track = _temp.AddFile(@"Music\1.mp3");
        PlaylistFile.Write(_temp.PathOf("list.afpl"), [track]);
        Directory.CreateDirectory(_temp.PathOf(@"Else\where"));

        File.Move(_temp.PathOf("list.afpl"), _temp.PathOf(@"Else\where\list.afpl"));

        Assert.Equal([track], PlaylistFile.Read(_temp.PathOf(@"Else\where\list.afpl")).Tracks);
    }

    [Fact]
    public void M3u_has_a_label_and_a_relative_path_for_each_track()
    {
        string tagged = _temp.AddFile(@"A\1.mp3"), titleOnly = _temp.AddFile(@"A\2.mp3"), untagged = _temp.AddFile(@"A\3.mp3");
        string file = _temp.PathOf("list.m3u8");

        PlaylistFile.Write(file, [tagged, titleOnly, untagged], path =>
            path == tagged ? new TrackSummary(path, "Title", "Artist", "Album")
            : path == titleOnly ? new TrackSummary(path, "Only\r\ntitle", "", "")
            : null);

        Assert.Equal(
            ["#EXTM3U", "#EXTINF:-1,Artist - Title", @"A\1.mp3", "#EXTINF:-1,Only  title", @"A\2.mp3", "#EXTINF:-1,3", @"A\3.mp3"],
            File.ReadAllLines(file));
        Assert.NotEqual(0xEF, File.ReadAllBytes(file)[0]);      // no BOM: some players would read it as part of the first line
    }

    [Fact]
    public void Afpl_stores_both_paths_and_the_tags_it_has()
    {
        string track = _temp.AddFile(@"Blå\1.mp3");
        string file = _temp.PathOf("list.afpl");

        PlaylistFile.Write(file, [track], path => new TrackSummary(path, "Sønderho", "", ""));

        string text = File.ReadAllText(file);
        Assert.Contains("Sønderho", text);      // readable, not \u00F8
        using JsonDocument doc = JsonDocument.Parse(text);
        Assert.Equal(1, doc.RootElement.GetProperty("version").GetInt32());
        JsonElement entry = Assert.Single(doc.RootElement.GetProperty("tracks").EnumerateArray());
        Assert.Equal(@"Blå\1.mp3", entry.GetProperty("path").GetString());
        Assert.Equal(track, entry.GetProperty("fullPath").GetString());
        Assert.Equal("Sønderho", entry.GetProperty("title").GetString());
        Assert.False(entry.TryGetProperty("artist", out _));
    }

    [Theory]
    [InlineData("list.afpl")]
    [InlineData("list.m3u8")]
    public void Failed_save_keeps_the_old_playlist_and_leaves_no_temporary_file(string name)
    {
        string file = WriteText(name, "old");

        // Another program has the playlist open, so the finished temporary file cannot replace it.
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<Exception>(() => PlaylistFile.Write(file, [_temp.AddFile("1.mp3")]));

        Assert.Equal("old", File.ReadAllText(file));
        Assert.Empty(Directory.GetFiles(_temp.Root, "*.tmp"));
    }

    [Fact]
    public void Saving_replaces_the_old_playlist_and_creates_the_folder()
    {
        string a = _temp.AddFile("a.mp3"), b = _temp.AddFile("b.mp3");
        string file = _temp.PathOf(@"New folder\list.m3u8");

        PlaylistFile.Write(file, [a, b]);
        PlaylistFile.Write(file, [b]);

        Assert.Equal([b], PlaylistFile.Read(file).Tracks);
    }

    // ------------------------------------------------------------------ reading other people's playlists

    [Fact]
    public void Missing_and_unsupported_entries_are_counted_and_skipped()
    {
        string good = _temp.AddFile("good.mp3");
        _temp.AddFile("cover.jpg");
        string file = WriteText("list.m3u", "#EXTM3U\n\n  good.mp3  \ngone.mp3\ncover.jpg\nhttp://example.com/stream.mp3\n# note\n");

        PlaylistFileContents contents = PlaylistFile.Read(file);

        Assert.Equal([good], contents.Tracks);
        Assert.Equal(1, contents.MissingCount);
        Assert.Equal(2, contents.UnsupportedCount);
    }

    [Fact]
    public void Every_way_of_writing_a_path_finds_the_track_and_duplicates_are_dropped()
    {
        string track = _temp.AddFile(@"My music\1.mp3");
        string file = WriteText("list.m3u8", string.Join("\r\n",
            @"My music\1.mp3", "My music/1.mp3", @".\MY MUSIC\1.MP3", "\"My music\\1.mp3\"", track, new Uri(track).AbsoluteUri));

        PlaylistFileContents contents = PlaylistFile.Read(file);

        Assert.Equal([track], contents.Tracks);
        Assert.Equal(0, contents.MissingCount);
        Assert.Equal(0, contents.UnsupportedCount);
    }

    public static TheoryData<string> Encodings => ["utf-8", "utf-8 with BOM", "utf-16", "latin1"];

    [Theory]
    [MemberData(nameof(Encodings))]
    public void M3u_is_read_in_the_encoding_it_was_saved_in(string name)
    {
        Encoding encoding = name switch
        {
            "utf-8" => new UTF8Encoding(false),
            "utf-8 with BOM" => new UTF8Encoding(true),
            "utf-16" => Encoding.Unicode,
            _ => Encoding.Latin1,
        };
        string track = _temp.AddFile("Rødgrød.mp3");

        Assert.Equal([track], PlaylistFile.Read(WriteText("list.m3u", "Rødgrød.mp3\r\n", encoding)).Tracks);
    }

    [Fact]
    public void Hand_edited_afpl_may_have_comments_trailing_commas_and_only_one_path()
    {
        string a = _temp.AddFile("a.mp3"), b = _temp.AddFile("b.mp3");
        string file = WriteText("list.afpl", $$"""
            {
              // for Saturday
              "Tracks": [
                { "path": "a.mp3" },
                { "fullPath": {{Json(b)}} },
                { "title": "no path at all" },
              ],
            }
            """);

        Assert.Equal([a, b], PlaylistFile.Read(file).Tracks);
    }

    [Fact]
    public void Afpl_prefers_the_relative_path()
    {
        string near = _temp.AddFile(@"Here\1.mp3"), far = _temp.AddFile(@"There\1.mp3");
        string file = WriteText(@"Here\list.afpl", $$"""{ "tracks": [ { "path": "1.mp3", "fullPath": {{Json(far)}} } ] }""");

        Assert.Equal([near], PlaylistFile.Read(file).Tracks);
    }

    [Theory]
    [InlineData("list.afpl", "{}")]
    [InlineData("list.m3u", "")]
    public void Playlist_without_tracks_is_empty_not_an_error(string name, string text) =>
        Assert.Empty(PlaylistFile.Read(WriteText(name, text)).Tracks);

    [Fact]
    public void Unreadable_playlist_file_throws()
    {
        Assert.Throws<JsonException>(() => PlaylistFile.Read(WriteText("broken.afpl", "not json")));
        Assert.Throws<InvalidDataException>(() => PlaylistFile.Read(WriteText("null.afpl", "null")));
        Assert.Throws<FileNotFoundException>(() => PlaylistFile.Read(_temp.PathOf("gone.m3u")));
    }
}
