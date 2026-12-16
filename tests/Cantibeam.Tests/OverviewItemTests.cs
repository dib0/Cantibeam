using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;

namespace Cantibeam.Tests;

/// <summary>The order of service slide: the titles of the other items in the schedule.</summary>
public sealed class OverviewItemTests
{
    private static SlideOptions With(params ScheduleItem[] items) => new() { ScheduleItems = items };

    [Fact]
    public void The_overview_lists_the_other_items_and_leaves_overviews_and_empty_titles_out()
    {
        var overview = new OverviewItem("Today");
        var song = new SongItem(new Song { Title = "Psalm 42", Lyrics = "One\n\nTwo\n\nThree" }) { Verses = "1, 3" };
        var slide = Assert.Single(overview.BuildSlides(With(new TextItem("Welcome", "Hi"), overview, song, new TextItem(" ", "x"), new OverviewItem("Again"))));
        Assert.Equal("Today", slide.Label);
        Assert.Equal(["Welcome", "Psalm 42: 1, 3"], slide.Lines);
        Assert.Equal(ScheduleItemKind.Overview, overview.Kind);
        Assert.Equal("Order of service", ScheduleItemTypes.Of(ScheduleItemKind.Overview).DisplayName());
    }

    [Fact]
    public void An_empty_schedule_shows_the_title() =>
        Assert.Equal(["Today"], Assert.Single(new OverviewItem("Today").BuildSlides(new SlideOptions())).Lines);

    [Fact]
    public void A_long_schedule_is_spread_evenly_over_slides()
    {
        var items = Enumerable.Range(1, OverviewItem.MaxLinesPerSlide + 2).Select(i => (ScheduleItem)new TextItem($"Item {i}", "x")).ToArray();
        var slides = new OverviewItem("Today").BuildSlides(With(items));
        Assert.Equal(["Today (1/2)", "Today (2/2)"], slides.Select(s => s.Label));
        Assert.Equal([7, 7], slides.Select(s => s.Lines.Count));
        Assert.Equal("Item 14", slides[1].Lines[^1]);
    }
}
