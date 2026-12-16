namespace Cantibeam.Core.Schedules;

/// <summary>
/// The order of service on screen: the titles of the other items in the schedule, one per line, so the
/// congregation sees what is coming. It follows the schedule, so it is always up to date.
/// </summary>
public sealed class OverviewItem(string title) : ScheduleItem
{
    /// <summary>The most lines on one overview slide; a longer schedule is spread evenly over more slides.</summary>
    public const int MaxLinesPerSlide = 12;

    public string Name { get; set; } = title;

    public override ScheduleItemKind Kind => ScheduleItemKind.Overview;

    public override string Title => Name;

    /// <summary>The lines of the overview: the titles of the schedule's items, other overviews left out.</summary>
    public static IReadOnlyList<string> Lines(IEnumerable<ScheduleItem> items) =>
        [.. items.Where(i => i is not OverviewItem).Select(i => i.Title).Where(t => !string.IsNullOrWhiteSpace(t))];

    public override IReadOnlyList<Slide> BuildSlides(SlideOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var lines = Lines(options.ScheduleItems);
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
