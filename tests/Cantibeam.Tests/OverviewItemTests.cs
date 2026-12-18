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
    public void A_hymn_board_lists_the_songs_by_song_book_number_and_verses()
    {
        var board = new OverviewItem("Liedbord") { IsHymnBoard = true };
        var psalm = new SongItem(new Song { Title = "Zoals het hert", SongBook = "Psalm", SongNumber = "42", Lyrics = "1\nOne\n\n2\nTwo\n\n3\nThree" }) { Verses = "1, 3" };
        var opwekking = new SongItem(new Song { Title = "Tienduizend redenen", SongBook = "Opwekking", SongNumber = "733" });
        var untitled = new SongItem(new Song { Title = "  " });
        var noNumber = new SongItem(new Song { Title = "Amazing Grace" }) { Verses = "2" };
        var slide = Assert.Single(board.BuildSlides(With(new TextItem("Welcome", "Hi"), board, psalm, untitled, opwekking, noNumber)));
        Assert.Equal("Liedbord", slide.Label);
        Assert.Equal(["Psalm 42: 1, 3", "Opwekking 733", "Amazing Grace: 2"], slide.Lines);

        // Kept in step with the schedule: another order, other verses.
        psalm.Verses = "1, 5";
        Assert.Equal(["Opwekking 733", "Psalm 42: 1, 5"], Assert.Single(board.BuildSlides(With(opwekking, psalm))).Lines);

        // Without songs it shows its title; the order of service still shows every item.
        Assert.Equal(["Liedbord"], Assert.Single(board.BuildSlides(With(new TextItem("Welcome", "Hi")))).Lines);
        Assert.Equal(["Zoals het hert: 1, 5"], Assert.Single(new OverviewItem("Today").BuildSlides(With(psalm))).Lines);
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
