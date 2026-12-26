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
    Overview,
    Web,
    Design,
}

/// <summary>Options that affect how items are split into slides.</summary>
public sealed record SlideOptions
{
    /// <summary>Longer sections are split into evenly sized slides. 0 disables splitting.</summary>
    public int MaxLinesPerSlide { get; init; } = 8;

    public int MaxVersesPerSlide { get; init; } = 2;

    /// <summary>Soft limit on characters per Bible slide, so long verses get a slide each.</summary>
    public int MaxCharsPerBibleSlide { get; init; } = 350;

    /// <summary>The font size range of Bible text (pt at 1080p); null uses the general range.</summary>
    public double? BibleMinFontSize { get; init; }

    public double? BibleMaxFontSize { get; init; }

    public bool ShowSongFooter { get; init; } = true;

    /// <summary>With <see cref="ShowSongFooter"/>, shows the title, author and copyright on a song's first slide only.</summary>
    public bool SongFooterFirstSlideOnly { get; init; }

    public string ChurchCcliNumber { get; init; } = string.Empty;

    public bool CapitaliseFirstLetter { get; init; }

    /// <summary>The items of the schedule being shown, for the order of service overview.</summary>
    public IReadOnlyList<ScheduleItem> ScheduleItems { get; init; } = [];
}

/// <summary>
/// An item the user can give a name of their own in the schedule. A song and a Bible passage are not: they are called
/// what they are.
/// </summary>
public interface INamedItem
{
    /// <summary>The name in the schedule. For an item named after its file, an empty name gives the file's name back.</summary>
    string Name { get; set; }
}

/// <summary>An entry in the order of service.</summary>
public abstract class ScheduleItem : System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>Tells the views that <paramref name="property"/> changed.</summary>
    protected void OnPropertyChanged(string property) =>
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(property));

    /// <summary>
    /// What is wrong with this item, in words for the user (a missing file, a presentation that could not
    /// be opened), or null. Shown as a badge on the item; not saved.
    /// </summary>
    public string? Problem
    {
        get;
        set
        {
            if (!string.Equals(field, value, StringComparison.Ordinal))
            {
                field = value;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Problem)));
            }
        }
    }

    /// <summary>
    /// Keeps the name the user gave an item that is named after its file: a blank name, or the file's own, is none.
    /// </summary>
    protected void SetOwnName(ref string? field, string? value, string fileName)
    {
        var name = string.IsNullOrWhiteSpace(value) || string.Equals(value.Trim(), fileName, StringComparison.Ordinal) ? null : value.Trim();
        if (!string.Equals(field, name, StringComparison.Ordinal))
        {
            field = name;
            OnPropertyChanged(nameof(INamedItem.Name));
            OnPropertyChanged(nameof(Title));
        }
    }

    /// <summary>What happens when this item goes live, such as a signal to the lights or a stage message.</summary>
    public IReadOnlyList<Settings.StreamDeckKey> Actions { get; set; } = [];

    /// <summary>Puts the next item live when this one has ended; only for items that end (<see cref="CanEnd"/>).</summary>
    public bool ContinueWhenDone { get; set; }

    /// <summary>Whether this item ends by itself: video, audio, a countdown, or slides that move on by themselves.</summary>
    public virtual bool CanEnd => false;

    /// <summary>The files this item shows or plays; empty for items made of text.</summary>
    public virtual IReadOnlyList<string> Files => [];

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
