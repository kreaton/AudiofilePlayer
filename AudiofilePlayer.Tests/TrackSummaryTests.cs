using AudiofilePlayer.Core;

namespace AudiofilePlayer.Tests;

public class TrackSummaryTests
{
    private static bool Matches(TrackSummary track, string query) => track.Matches(TrackSummary.SplitQuery(query));

    [Theory]
    [InlineData("tears bonnie", true)]
    [InlineData("BEYONCE", true)]
    [InlineData("07", true)]
    [InlineData("bonnie dylan", false)]
    public void Matches_every_word_in_any_order_without_accents(string query, bool expected) =>
        Assert.Equal(expected, Matches(new TrackSummary(@"C:\Music\07.mp3", "Save Up All Your Tears", "Bonnie Tyler, Beyoncé", ""), query));

    /// <summary>The search list finds its selected row by equality and hash code: if those change, Enter plays the wrong track.</summary>
    [Fact]
    public void Searching_does_not_change_equality()
    {
        var track = new TrackSummary(@"C:\Music\1.mp3", "Title", "Artist", "Album");
        var same = new TrackSummary(@"C:\Music\1.mp3", "Title", "Artist", "Album");
        int hash = track.GetHashCode();

        Matches(track, "title");

        Assert.Equal(hash, track.GetHashCode());
        Assert.Equal(same, track);
    }
}
