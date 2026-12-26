namespace Cantibeam.Core.Schedules;

/// <summary>
/// The order of service on screen: the titles of the other items in the schedule, one per line, so the
/// congregation sees what is coming. As a hymn board (liedbord) it shows only the songs, by song book, number and
/// the verses chosen: "Psalm 42: 1, 3". It follows the schedule, so it is always up to date.
/// </summary>
public sealed class OverviewItem(string title) : ScheduleItem, INamedItem
{
    /// <summary>The most lines on one overview slide; a longer schedule is spread evenly over more slides.</summary>
    public const int MaxLinesPerSlide = 12;

    public string Name { get; set; } = title;

    /// <summary>Whether this is a hymn board (liedbord): only the songs, by song book, number and chosen verses.</summary>
    public bool IsHymnBoard { get; init; }

    public override ScheduleItemKind Kind => ScheduleItemKind.Overview;

    public override string Title => Name;

    /// <summary>The lines of the overview: the titles of the schedule's items, other overviews left out.</summary>
    public static IReadOnlyList<string> Lines(IEnumerable<ScheduleItem> items) =>
        [.. items.Where(i => i is not OverviewItem).Select(i => i.Title).Where(t => !string.IsNullOrWhiteSpace(t))];

    /// <summary>The lines of a hymn board: every song of the schedule as on a hymn board, in schedule order.</summary>
    public static IReadOnlyList<string> HymnBoardLines(IEnumerable<ScheduleItem> items) =>
        [.. items.OfType<SongItem>().Select(BoardLine).Where(l => l.Length > 0)];

    /// <summary>
    /// A song as a hymn board shows it: its song book and number ("Psalm 42", "Opwekking 733"), or its title when it
    /// has no number, then the verses to sing: "Psalm 42: 1, 3".
    /// </summary>
    public static string BoardLine(SongItem song)
    {
        ArgumentNullException.ThrowIfNull(song);
        var name = song.Song.Reference is { Length: > 0 } reference ? reference : song.Song.Title.Trim();
        return name.Length == 0 || song.Verses is null ? name : $"{name}: {song.Verses}";
    }

    public override IReadOnlyList<Slide> BuildSlides(SlideOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var lines = IsHymnBoard ? HymnBoardLines(options.ScheduleItems) : Lines(options.ScheduleItems);
        if (lines.Count == 0)
        {
            return [new Slide { Label = Title, Lines = [Title] }];
        }

        var slides = (lines.Count + MaxLinesPerSlide - 1) / MaxLinesPerSlide;
        var perSlide = (lines.Count + slides - 1) / slides;
        return [.. lines.Chunk(perSlide).Select((chunk, i) => new Slide
        {
            Label = slides == 1 ? Title : $"{Title} ({i + 1}/{slides})",
            Lines = chunk,
        })];
    }
}
