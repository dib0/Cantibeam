namespace Cantibeam.Core.Schedules;

public sealed class ImageItem(string path) : ScheduleItem
{
    public string Path { get; } = path;

    public override ScheduleItemKind Kind => ScheduleItemKind.Image;

    public override string Title => System.IO.Path.GetFileName(Path);

    public override IReadOnlyList<Slide> BuildSlides(SlideOptions options) =>
        [new Slide { Label = Title, ImagePath = Path }];
}

public sealed class VideoItem(string path) : ScheduleItem
{
    public string Path { get; } = path;

    public override ScheduleItemKind Kind => ScheduleItemKind.Video;

    public override string Title => System.IO.Path.GetFileName(Path);

    public override IReadOnlyList<Slide> BuildSlides(SlideOptions options) =>
        [new Slide { Label = Title, VideoPath = Path }];
}

/// <summary>Free text, for announcements or a custom slide. Blank lines separate slides.</summary>
public sealed class TextItem(string title, string text) : ScheduleItem
{
    private readonly string _title = title;

    public string Text { get; set; } = text;

    public override ScheduleItemKind Kind => ScheduleItemKind.Text;

    public override string Title => _title;

    public override IReadOnlyList<Slide> BuildSlides(SlideOptions options) =>
        Lyrics.LyricsParser.Parse(Text)
            .Select((s, i) => new Slide { Label = string.IsNullOrEmpty(s.Title) ? $"{i + 1}" : s.Title, Lines = s.Lines, IsProse = true })
            .ToArray();
}
