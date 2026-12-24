using AudiofilePlayer.Core;

namespace AudiofilePlayer.Tests;

public sealed class SettingsTests : IDisposable
{
    private const string Rock = @"C:\Music\Rock", Jazz = @"C:\Music\Jazz", Pop = @"C:\Music\Pop";

    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private string FilePath => _temp.PathOf(@"App\settings.json");

    /// <summary>What a player does when it starts.</summary>
    private Settings Open() => Settings.Load(FilePath);

    // ------------------------------------------------------------------ two players at once

    [Fact]
    public void Closing_a_player_keeps_a_favorite_added_in_another()
    {
        Settings first = Open(), second = Open();

        second.SetFavorite(Rock, true);
        first.Update(s => s.Volume = 30);

        Assert.Equal([Rock], Open().FavoriteFolders);
        Assert.Equal(30, Open().Volume);
    }

    [Fact]
    public void Closing_a_player_does_not_bring_back_a_favorite_removed_in_another()
    {
        Open().SetFavorite(Rock, true);
        Settings first = Open(), second = Open();

        second.SetFavorite(Rock, false);
        first.Update(s => s.Volume = 30);

        Assert.Empty(Open().FavoriteFolders);
    }

    [Fact]
    public void Favorites_changed_in_two_players_are_combined()
    {
        Open().SetFavorite(Rock, true);
        Settings first = Open(), second = Open();

        first.SetFavorite(Jazz, true);
        second.SetFavorite(Pop, true);
        second.SetFavorite(Rock, false);

        Assert.Equal([Jazz, Pop], Open().FavoriteFolders);
        Assert.Equal([Jazz, Pop], second.FavoriteFolders);
        first.ReloadFavorites();
        Assert.Equal([Jazz, Pop], first.FavoriteFolders);
    }

    [Fact]
    public async Task Changes_made_at_the_same_moment_are_all_kept()
    {
        const int Each = 25;
        using var start = new Barrier(2);
        Task Player(string name) => Task.Factory.StartNew(() =>
        {
            Settings settings = Open();
            start.SignalAndWait();
            for (int i = 0; i < Each; i++) settings.SetFavorite($@"C:\{name}\{i}", true);
        }, TaskCreationOptions.LongRunning);

        await Task.WhenAll(Player("A"), Player("B"));

        Assert.Equal(2 * Each, Open().FavoriteFolders.Count);
        Assert.Equal([FilePath], Directory.GetFiles(_temp.PathOf("App")));      // no .lock or .tmp left behind
    }

    // ------------------------------------------------------------------ favorites

    [Fact]
    public void Favorite_is_recognized_however_its_path_is_spelled()
    {
        Settings settings = Open();
        settings.SetFavorite(Rock + @"\", true);
        settings.SetFavorite(Rock.ToUpperInvariant(), true);

        Assert.Equal([Rock], settings.FavoriteFolders);
        Assert.True(settings.IsFavorite(@"c:\music\jazz\..\rock"));
        Assert.False(settings.IsFavorite(Jazz));

        settings.SetFavorite(Rock.ToLowerInvariant(), false);
        Assert.Empty(Open().FavoriteFolders);
    }

    // ------------------------------------------------------------------ the file

    [Fact]
    public void Without_a_file_the_defaults_are_used()
    {
        Settings settings = Open();

        Assert.Equal(80, settings.Volume);
        Assert.Equal(4, settings.CrossfadeSeconds);
        Assert.Empty(settings.FavoriteFolders);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("""{ "FavoriteFolders": null }""")]
    public void Damaged_file_gives_the_defaults(string text)
    {
        File.WriteAllText(_temp.AddFile(@"App\settings.json"), text);

        Assert.Equal(80, Open().Volume);
        Assert.Empty(Open().FavoriteFolders);
    }

    [Fact]
    public void File_damaged_while_a_player_is_open_is_repaired_from_that_player()
    {
        Settings settings = Open();
        settings.SetFavorite(Rock, true);
        File.WriteAllText(FilePath, "not json");

        settings.Update(s => s.Volume = 30);

        Assert.Equal([Rock], Open().FavoriteFolders);
        Assert.Equal(30, Open().Volume);
    }

    [Fact]
    public void Values_out_of_range_are_corrected()
    {
        File.WriteAllText(_temp.AddFile(@"App\settings.json"), """{ "Volume": 500, "CrossfadeSeconds": 0, "PauseFadeSeconds": 99 }""");

        Assert.Equal(100, Open().Volume);
        Assert.Equal(1, Open().CrossfadeSeconds);
        Assert.Equal(5, Open().PauseFadeSeconds);
    }

    [Fact]
    public void Settings_from_the_old_app_name_are_carried_over()
    {
        string legacy = _temp.AddFile(@"Old\settings.json");
        File.WriteAllText(legacy, """{ "Volume": 12, "FavoriteFolders": ["C:\\Music\\Rock"] }""");

        Settings settings = Settings.Load(FilePath, legacy);
        settings.Update(s => s.Shuffle = true);

        Assert.Equal(12, Open().Volume);
        Assert.Equal([Rock], Open().FavoriteFolders);
        Assert.True(Open().Shuffle);
    }

    [Fact]
    public void File_that_stays_locked_is_left_alone_and_nothing_throws()
    {
        Settings settings = Open();
        settings.SetFavorite(Rock, true);

        using (new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
            settings.Update(s => s.Volume = 30);

        Assert.Equal([Rock], Open().FavoriteFolders);
        Assert.Equal(80, Open().Volume);
        Assert.Equal(30, settings.Volume);
    }
}
