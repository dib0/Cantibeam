namespace Cantibeam.Core.Schedules;

public sealed class ImageItem(string path) : ScheduleItem, INamedItem
{
    public string Path { get; } = path;

    public override IReadOnlyList<string> Files => [Path];

    public override ScheduleItemKind Kind => ScheduleItemKind.Image;

    /// <summary>The name the file had when it was added; a schedule file stores media under made-up names.</summary>
    public string FileName { get; init; } = System.IO.Path.GetFileName(path);

    public override string Title => Name;

    private string? _name;

    /// <summary>The name in the schedule: the user's own, or else the file's name. An empty name gives the file's name back.</summary>
    public string Name
    {
        get => _name ?? FileName;
        set => SetOwnName(ref _name, value, FileName);
    }

    /// <summary>The name the user gave the item; null when it goes by the file's name.</summary>
    public string? OwnName => _name;

    public override IReadOnlyList<Slide> BuildSlides(SlideOptions options) =>
        [new Slide { Label = Title, ImagePath = Path }];
}

/// <summary>An item whose slides can move on by themselves: a group of pictures, a presentation or an announcement.</summary>
public abstract class TimedItem : ScheduleItem
{
    /// <summary>The longest wait between slides.</summary>
    public const int MaxAdvanceSeconds = 3600;

    /// <summary>Seconds each slide shows before the next one comes by itself; 0 waits for Next, as usual.</summary>
    public int AdvanceSeconds
    {
        get;
        set => field = Math.Clamp(value, 0, MaxAdvanceSeconds);
    }

    /// <summary>After the last slide, starts again from the first (a slideshow before the service).</summary>
    public bool Loop { get; set; }

    /// <summary>Whether the slides move on by themselves.</summary>
    public bool IsSlideshow => AdvanceSeconds > 0;

    /// <summary>Whether there is something to show yet: a presentation first has to be made into pictures.</summary>
    public virtual bool IsReady => true;

    public override bool CanEnd => IsSlideshow && !Loop;
}

/// <summary>Several pictures in one schedule item, one slide each (Quelea's image group).</summary>
public sealed class ImageGroupItem(string title, IReadOnlyList<string> paths) : TimedItem, INamedItem
{
    public IReadOnlyList<string> Paths { get; } = paths;

    public override IReadOnlyList<string> Files => Paths;

    /// <summary>The names the files had when they were added, for the slide labels.</summary>
    public IReadOnlyList<string> FileNames { get; init; } = [.. paths.Select(System.IO.Path.GetFileName).OfType<string>()];

    public override ScheduleItemKind Kind => ScheduleItemKind.ImageGroup;

    /// <summary>The name in the schedule.</summary>
    public string Name { get; set; } = title;

    public override string Title => Name;

    /// <summary>A title for pictures picked together: the name of their folder.</summary>
    public static string TitleFor(IReadOnlyList<string> paths) =>
        paths.Count > 0 && System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(paths[0])) is { Length: > 0 } folder
            ? folder
            : CoreText.T("Pictures");

    public override IReadOnlyList<Slide> BuildSlides(SlideOptions options) =>
        [.. Paths.Select((p, i) => new Slide { Label = i < FileNames.Count ? FileNames[i] : System.IO.Path.GetFileName(p), ImagePath = p })];
}

public sealed class VideoItem(string path) : ScheduleItem, INamedItem
{
    public string Path { get; } = path;

    public override IReadOnlyList<string> Files => [Path];

    public override ScheduleItemKind Kind => ScheduleItemKind.Video;

    public override bool CanEnd => true;

    /// <summary>The name the file had when it was added; a schedule file stores media under made-up names.</summary>
    public string FileName { get; init; } = System.IO.Path.GetFileName(path);

    public override string Title => Name;

    private string? _name;

    /// <summary>The name in the schedule: the user's own, or else the file's name. An empty name gives the file's name back.</summary>
    public string Name
    {
        get => _name ?? FileName;
        set => SetOwnName(ref _name, value, FileName);
    }

    /// <summary>The name the user gave the item; null when it goes by the file's name.</summary>
    public string? OwnName => _name;

    public override IReadOnlyList<Slide> BuildSlides(SlideOptions options) =>
        [new Slide { Label = Title, VideoPath = Path }];
}

/// <summary>Music or another sound file. The projector keeps showing the theme background while it plays.</summary>
public sealed class AudioItem(string path) : ScheduleItem, INamedItem
{
    public string Path { get; } = path;

    public override IReadOnlyList<string> Files => [Path];

    public override ScheduleItemKind Kind => ScheduleItemKind.Audio;

    public override bool CanEnd => true;

    /// <summary>The name the file had when it was added; a schedule file stores media under made-up names.</summary>
    public string FileName { get; init; } = System.IO.Path.GetFileName(path);

    public override string Title => Name;

    private string? _name;

    /// <summary>The name in the schedule: the user's own, or else the file's name. An empty name gives the file's name back.</summary>
    public string Name
    {
        get => _name ?? FileName;
        set => SetOwnName(ref _name, value, FileName);
    }

    /// <summary>The name the user gave the item; null when it goes by the file's name.</summary>
    public string? OwnName => _name;

    public override IReadOnlyList<Slide> BuildSlides(SlideOptions options) =>
        [new Slide { Label = Title, AudioPath = Path }];
}

/// <summary>
/// A PDF or PowerPoint presentation. The program renders its pages to pictures (<see cref="Pages"/>)
/// after it is added or opened; until then, or when that fails, one slide says so.
/// </summary>
public sealed class PresentationItem(string path) : TimedItem, INamedItem
{
    public string Path { get; } = path;

    public override IReadOnlyList<string> Files => [Path];

    public override ScheduleItemKind Kind => ScheduleItemKind.Presentation;

    /// <summary>The name the file had when it was added; a schedule file stores media under made-up names.</summary>
    public string FileName { get; init; } = System.IO.Path.GetFileName(path);

    /// <summary>The user's own name for it, or else the file's name, with the slides when only some are shown.</summary>
    public override string Title => _name ?? (SlideNumbers is { } chosen ? CoreText.F("{0} (slides {1})", FileName, chosen) : FileName);
    private string? _name;

    /// <summary>The name in the schedule: the user's own, or else the file's name. An empty name gives the file's name back.</summary>
    public string Name
    {
        get => _name ?? FileName;
        set => SetOwnName(ref _name, value, FileName);
    }

    /// <summary>The name the user gave the item; null when it goes by the file's name.</summary>
    public string? OwnName => _name;

    /// <summary>
    /// The slides to show, such as "1-3, 5", so one presentation can be used in several places with other slides; null
    /// shows them all. The numbers are those of the file.
    /// </summary>
    public string? SlideNumbers
    {
        get;
        set
        {
            var chosen = SlideSelection.Parse(value) is { } numbers ? SlideSelection.Format(numbers) : null;
            if (!string.Equals(field, chosen, StringComparison.Ordinal))
            {
                field = chosen;
                OnPropertyChanged(nameof(SlideNumbers));
                OnPropertyChanged(nameof(Title));
            }
        }
    }

    /// <summary>The longest name a slide can have.</summary>
    public const int MaxSlideNameLength = 200;

    /// <summary>
    /// The names the user gave slides, by the slide's number in the file, such as "Welcome" for slide 1; a slide
    /// without one is called by its number. Blank names are left out.
    /// </summary>
    public IReadOnlyDictionary<int, string> SlideNames
    {
        get;
        set => field = (value ?? throw new ArgumentNullException(nameof(value)))
            .Where(n => n.Key > 0 && !string.IsNullOrWhiteSpace(n.Value))
            .ToDictionary(n => n.Key, n => n.Value.Trim() is { Length: > MaxSlideNameLength } name ? name[..MaxSlideNameLength] : n.Value.Trim());
    } = new Dictionary<int, string>();

    /// <summary>What slide <paramref name="slide"/> of the file is called: the user's name for it, or else "Slide 3".</summary>
    public string SlideName(int slide) => SlideNames.TryGetValue(slide, out var name) ? name : NumberName(slide);

    /// <summary>What a slide is called by its number alone.</summary>
    public static string NumberName(int slide) => CoreText.F("Slide {0}", slide);

    /// <summary>
    /// <see cref="SlideNames"/> with slide <paramref name="slide"/> called <paramref name="name"/>; a blank name, or
    /// the one it has by its number, takes the slide's own name away.
    /// </summary>
    public IReadOnlyDictionary<int, string> WithSlideName(int slide, string? name)
    {
        var names = SlideNames.ToDictionary(n => n.Key, n => n.Value);
        names.Remove(slide);
        if (slide > 0 && name?.Trim() is { Length: > 0 } given && !string.Equals(given, NumberName(slide), StringComparison.Ordinal))
        {
            names[slide] = given;
        }

        return names;
    }

    /// <summary>The speaker notes by slide number, for the operator; filled in with <see cref="Pages"/>.</summary>
    public IReadOnlyDictionary<int, string> Notes { get; set; } = new Dictionary<int, string>();

    /// <summary>The numbers of the slides in the file, in order; empty until rendered.</summary>
    public IReadOnlyList<int> AllSlides => [.. Pages.Select((page, i) => SlideOf(page, i).Slide).Distinct()];

    /// <summary>The numbers of the slides this item shows, in order; empty until rendered.</summary>
    public IReadOnlyList<int> SlidesShown => SlideSelection.Parse(SlideNumbers) is { } chosen ? [.. chosen.Intersect(AllSlides)] : AllSlides;

    /// <summary>One picture per page, in order; empty until rendered.</summary>
    public IReadOnlyList<string> Pages { get; set; } = [];

    public override bool IsReady => Pages.Count > 0;

    public override IReadOnlyList<Slide> BuildSlides(SlideOptions options)
    {
        if (Pages.Count == 0)
        {
            return [new Slide { Label = Title, Lines = [Title, Problem ?? CoreText.T("Preparing the slides...")], IsProse = true }];
        }

        var pages = Pages.Select((page, i) => (Page: page, Number: SlideOf(page, i))).ToLookup(p => p.Number.Slide);
        var shown = SlidesShown;
        return shown.Count == 0
            ? [new Slide { Label = Title, Lines = [Title, CoreText.T("The file has none of the chosen slides.")], IsProse = true }]
            : [.. shown.SelectMany(n => pages[n]).Select(p => new Slide { Label = LabelOf(p.Number), ImagePath = p.Page, Number = p.Number.Slide, Notes = Notes.GetValueOrDefault(p.Number.Slide, string.Empty) })];
    }

    // "Slide 3", or "Slide 3.2" for a step of it; with a name of its own "Welcome", or "Welcome (2)".
    private string LabelOf((int Slide, int Step, string Label) number) =>
        !SlideNames.TryGetValue(number.Slide, out var name) ? CoreText.F("Slide {0}", number.Label)
        : number.Step > 0 ? $"{name} ({number.Step})"
        : name;

    // A slide that changes on a click has a picture for each step, named 003-1, 003-2 and so on: slide 3.1, 3.2.
    private static (int Slide, int Step, string Label) SlideOf(string page, int index)
    {
        var parts = System.IO.Path.GetFileNameWithoutExtension(page).Split('-');
        return parts.Length == 2 && int.TryParse(parts[0], System.Globalization.CultureInfo.InvariantCulture, out var slide) && int.TryParse(parts[1], System.Globalization.CultureInfo.InvariantCulture, out var step)
            ? (slide, step, $"{slide}.{step}")
            : parts.Length == 1 && int.TryParse(parts[0], System.Globalization.CultureInfo.InvariantCulture, out var whole) ? (whole, 0, $"{whole}") : (index + 1, 0, $"{index + 1}");
    }
}

/// <summary>Free text, for announcements or a custom slide. Blank lines separate slides.</summary>
public sealed class TextItem(string title, string text) : TimedItem, INamedItem
{
    public string Name { get; set; } = title;

    public string Text { get; set; } = text;

    public override ScheduleItemKind Kind => ScheduleItemKind.Text;

    public override string Title => Name;

    /// <summary>
    /// A picture, or a video that plays in a loop, shown behind the text instead of the theme's background;
    /// null keeps the theme's background. Whether it is a video follows from the file's extension.
    /// </summary>
    public string? BackgroundPath { get; set; }

    /// <summary>The name the background file had when it was chosen; a schedule file stores media under made-up names.</summary>
    public string? BackgroundName { get; set; }

    /// <summary>A title line above the text on every slide; null or empty for none.</summary>
    public string? Heading { get; set; }

    /// <summary>A link (a web address, or any text) shown as a QR code on every slide; null or empty for none.</summary>
    public string? Link { get; set; }

    /// <summary>Whether the background is a video rather than a picture.</summary>
    public bool HasVideoBackground => IsVideo(BackgroundPath);

    public override IReadOnlyList<string> Files => BackgroundPath is { Length: > 0 } background ? [background] : [];

    /// <summary>Whether a background file is a video; anything else counts as a picture.</summary>
    public static bool IsVideo(string? path) =>
        path is { Length: > 0 } && ScheduleItemTypes.ForFile(path)?.Kind == ScheduleItemKind.Video;

    /// <summary>The theme to show this item with: <paramref name="theme"/>, with this item's background when it has one.</summary>
    public Themes.Theme WithBackground(Themes.Theme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        return BackgroundPath is { Length: > 0 } background
            ? theme with { BackgroundKind = IsVideo(background) ? Themes.BackgroundKind.Video : Themes.BackgroundKind.Image, BackgroundPath = background }
            : theme;
    }

    public override IReadOnlyList<Slide> BuildSlides(SlideOptions options)
    {
        var heading = string.IsNullOrWhiteSpace(Heading) ? null : Heading.Trim();
        var link = string.IsNullOrWhiteSpace(Link) ? null : Link.Trim();
        var slides = Lyrics.LyricsParser.Parse(Text, comments: false)
            .Select((s, i) => new Slide { Label = string.IsNullOrEmpty(s.Title) ? $"{i + 1}" : s.Title, Lines = s.Lines, IsProse = true, Heading = heading, QrLink = link })
            .ToArray();

        // A title or a QR code alone still makes a slide.
        return slides.Length == 0 && (heading is not null || link is not null)
            ? [new Slide { Label = "1", IsProse = true, Heading = heading, QrLink = link }]
            : slides;
    }
}
