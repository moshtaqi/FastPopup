using FastPopup.Core.Storage;

namespace FastPopup.Core.Tests;

public class HistoryTrailTests
{
    private static HistoryTrail Trail(params string[] newestFirst)
    {
        var trail = new HistoryTrail();
        trail.Reset(newestFirst);
        return trail;
    }

    [Fact]
    public void Going_back_skips_the_word_already_on_screen()
    {
        var trail = Trail("record", "lake", "window");

        Assert.Equal("lake", trail.Older("Record"));
        Assert.Equal("window", trail.Older("lake"));
    }

    [Fact]
    public void Going_back_from_an_empty_box_starts_at_the_newest_word() =>
        Assert.Equal("record", Trail("record", "lake").Older(""));

    [Fact]
    public void Stops_at_both_ends()
    {
        var trail = Trail("record", "lake");

        Assert.Equal("lake", trail.Older("record"));
        Assert.Null(trail.Older("lake"));
        Assert.Equal("record", trail.Newer());
        Assert.Null(trail.Newer());
    }

    [Fact]
    public void Visits_a_repeated_word_once()
    {
        var trail = Trail("record", "lake", "record", "window");

        Assert.Equal("lake", trail.Older("record"));
        Assert.Equal("window", trail.Older("lake"));
    }

    [Fact]
    public void An_empty_history_goes_nowhere()
    {
        Assert.Null(Trail().Older("record"));
        Assert.Null(Trail().Newer());
    }
}
