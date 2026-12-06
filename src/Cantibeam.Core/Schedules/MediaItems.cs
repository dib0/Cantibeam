namespace Cantibeam.Core.Schedules;

public sealed class ImageItem(string path) : ScheduleItem
{
    public string Path { get; } = path;

    public override ScheduleItemKind Kind => ScheduleItemKind.Image;

    public override string Title => System.IO.Path.GetFileName(Path);

    public override IReadOnlyList<Slide> BuildSlides(SlideOptions options) =>
        [new Slide { Label = Title, ImagePath = Path }];
}

/// <summary>Several pictures in one schedule item, one slide each (Quelea's image group).</summary>
public sealed class ImageGroupItem(string title, IReadOnlyList<string> paths) : ScheduleItem
{
    public IReadOnlyList<string> Paths { get; } = paths;

    public override ScheduleItemKind Kind => ScheduleItemKind.ImageGroup;

    public override string Title { get; } = title;

    /// <summary>A title for pictures picked together: the name of their folder.</summary>
    public static string TitleFor(IReadOnlyList<string> paths) =>
        paths.Count > 0 && System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(paths[0])) is { Length: > 0 } folder
            ? folder
            : CoreText.T("Pictures");

    public override IReadOnlyList<Slide> BuildSlides(SlideOptions options) =>
        [.. Paths.Select(p => new Slide { Label = System.IO.Path.GetFileName(p), ImagePath = p })];
}

public sealed class VideoItem(string path) : ScheduleItem
{
    public string Path { get; } = path;

    public override ScheduleItemKind Kind => ScheduleItemKind.Video;

    public override string Title => System.IO.Path.GetFileName(Path);

    public override IReadOnlyList<Slide> BuildSlides(SlideOptions options) =>
        [new Slide { Label = Title, VideoPath = Path }];
}

/// <summary>Music or another sound file. The projector keeps showing the theme background while it plays.</summary>
public sealed class AudioItem(string path) : ScheduleItem
{
    public string Path { get; } = path;

    public override ScheduleItemKind Kind => ScheduleItemKind.Audio;

    public override string Title => System.IO.Path.GetFileName(Path);

    public override IReadOnlyList<Slide> BuildSlides(SlideOptions options) =>
        [new Slide { Label = Title, AudioPath = Path }];
}

/// <summary>
/// A PDF or PowerPoint presentation. The program renders its pages to pictures (<see cref="Pages"/>)
/// after it is added or opened; until then, or when that fails, one slide says so.
/// </summary>
public sealed class PresentationItem(string path) : ScheduleItem
{
    public string Path { get; } = path;

    public override ScheduleItemKind Kind => ScheduleItemKind.Presentation;

    public override string Title => System.IO.Path.GetFileName(Path);

    /// <summary>One picture per page, in order; empty until rendered.</summary>
    public IReadOnlyList<string> Pages { get; set; } = [];

    /// <summary>Why the pages could not be made, or null.</summary>
    public string? Problem { get; set; }

    public override IReadOnlyList<Slide> BuildSlides(SlideOptions options)
    {
        if (Pages.Count == 0)
        {
            return [new Slide { Label = Title, Lines = [Title, Problem ?? CoreText.T("Preparing the slides...")], IsProse = true }];
        }

        return [.. Pages.Select((page, i) => new Slide { Label = CoreText.F("Slide {0}", i + 1), ImagePath = page })];
    }
}

/// <summary>Free text, for announcements or a custom slide. Blank lines separate slides.</summary>
public sealed class TextItem(string title, string text) : ScheduleItem
{
    public string Name { get; set; } = title;

    public string Text { get; set; } = text;

    public override ScheduleItemKind Kind => ScheduleItemKind.Text;

    public override string Title => Name;

    public override IReadOnlyList<Slide> BuildSlides(SlideOptions options) =>
        Lyrics.LyricsParser.Parse(Text)
            .Select((s, i) => new Slide { Label = string.IsNullOrEmpty(s.Title) ? $"{i + 1}" : s.Title, Lines = s.Lines, IsProse = true })
            .ToArray();
}
