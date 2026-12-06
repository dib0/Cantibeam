using Cantibeam.Core.Themes;

namespace Cantibeam.Core.Schedules;

public enum ScheduleItemKind
{
    Song,
    BiblePassage,
    Image,
    Video,
    Text,
    Countdown,
    Audio,
    Presentation,
    ImageGroup,
}

/// <summary>Options that affect how items are split into slides.</summary>
public sealed record SlideOptions
{
    /// <summary>Longer sections are split into evenly sized slides. 0 disables splitting.</summary>
    public int MaxLinesPerSlide { get; init; } = 8;

    public int MaxVersesPerSlide { get; init; } = 2;

    /// <summary>Soft limit on characters per Bible slide, so long verses get a slide each.</summary>
    public int MaxCharsPerBibleSlide { get; init; } = 350;

    public bool ShowSongFooter { get; init; } = true;

    public string ChurchCcliNumber { get; init; } = string.Empty;

    public bool CapitaliseFirstLetter { get; init; }
}

/// <summary>An entry in the order of service.</summary>
public abstract class ScheduleItem
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public abstract ScheduleItemKind Kind { get; }

    public abstract string Title { get; }

    /// <summary>Theme override for this item; null uses the song's or global theme.</summary>
    public string? ThemeName { get; set; }

    public abstract IReadOnlyList<Slide> BuildSlides(SlideOptions options);

    public override string ToString() => Title;

    internal static IEnumerable<IReadOnlyList<string>> SplitEvenly(IReadOnlyList<string> lines, int maxLines)
    {
        if (maxLines <= 0 || lines.Count <= maxLines)
        {
            yield return lines;
            yield break;
        }

        var parts = (int)Math.Ceiling(lines.Count / (double)maxLines);
        var size = (int)Math.Ceiling(lines.Count / (double)parts);
        for (var i = 0; i < lines.Count; i += size)
        {
            yield return lines.Skip(i).Take(size).ToArray();
        }
    }
}
