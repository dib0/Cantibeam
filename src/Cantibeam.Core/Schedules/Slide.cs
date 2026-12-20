namespace Cantibeam.Core.Schedules;

/// <summary>One screenful of content, ready to render.</summary>
public sealed record Slide
{
    /// <summary>Short label shown in the slide list, such as "Verse 1" or "John 3:16".</summary>
    public string Label { get; init; } = string.Empty;

    public IReadOnlyList<string> Lines { get; init; } = [];

    /// <summary>
    /// Running text (Bible passages, announcements) that may wrap anywhere to fill the screen.
    /// When false (lyrics), each line is kept whole where possible and the font shrinks to fit it.
    /// </summary>
    public bool IsProse { get; init; }

    /// <summary>The smallest font size for this slide (pt at 1080p) instead of the general one, as for Bible text; null for the general one.</summary>
    public double? MinFontSize { get; init; }

    /// <summary>The largest font size for this slide instead of the general one; null for the general one.</summary>
    public double? MaxFontSize { get; init; }

    /// <summary>A title line above the text, larger and bold (announcements); null for none.</summary>
    public string? Heading { get; init; }

    /// <summary>A link shown as a QR code in the corner, for phones to scan (announcements); null for none.</summary>
    public string? QrLink { get; init; }

    /// <summary>For songs, the chord line above each entry of <see cref="Lines"/> (empty when none). Shown on the stage view.</summary>
    public IReadOnlyList<string> ChordLines { get; init; } = [];

    /// <summary>Optional second-language lines shown under the main text.</summary>
    public IReadOnlyList<string> TranslationLines { get; init; } = [];

    /// <summary>Shows <see cref="TranslationLines"/> in a column beside the text at the same size, as with two Bible translations.</summary>
    public bool SideBySide { get; init; }

    /// <summary>With <see cref="SideBySide"/>: the texts of a third and fourth column, such as more Bible translations.</summary>
    public IReadOnlyList<string> MoreColumns { get; init; } = [];

    /// <summary>Small print, such as song title, author and CCLI, or a Bible reference.</summary>
    public IReadOnlyList<string> FooterLines { get; init; } = [];

    /// <summary>For image items, the image to show full-screen.</summary>
    public string? ImagePath { get; init; }

    /// <summary>For presentations, the number of the slide in the file (a slide in steps has several pictures); 0 for other items.</summary>
    public int Number { get; init; }

    /// <summary>
    /// Notes for the operator, such as the speaker notes of a presentation; empty when none. Only the preview and live panels
    /// show them: never the projector, the stage screen, NDI or the phones.
    /// </summary>
    public string Notes { get; init; } = string.Empty;

    public bool HasNotes => Notes.Length > 0;

    /// <summary>For video items, the video to play full-screen.</summary>
    public string? VideoPath { get; init; }

    /// <summary>For audio items, the sound to play; the screen shows the theme background.</summary>
    public string? AudioPath { get; init; }

    /// <summary>For web pages, the address a browser on the projector shows.</summary>
    public string? WebAddress { get; init; }

    /// <summary>For slides made in Cantibeam: what is on it and where. <see cref="Lines"/> then holds its words.</summary>
    public DesignPage? Design { get; init; }

    /// <summary>The video or audio file this slide plays, if any.</summary>
    public string? MediaPath => VideoPath ?? AudioPath;

    /// <summary>For countdowns: the text is recomputed every second from this while the slide is shown.</summary>
    public CountdownSpec? Countdown { get; init; }

    /// <summary>The text for the slide lists, without formatting tags.</summary>
    public string PreviewText => Lines.Count > 0 ? Lyrics.InlineFormat.Strip(string.Join(Environment.NewLine, Lines)) : Label;

    /// <summary>
    /// What screen readers say for a slide in a list: its label and text. The record's own ToString,
    /// which lists every property, is what a ListBox would otherwise expose.
    /// </summary>
    public override string ToString() =>
        (Lines.Count > 0 && Label.Length > 0 ? $"{Label}: {Lyrics.InlineFormat.Strip(string.Join(" / ", Lines))}" : PreviewText)
        + (HasNotes ? $" ({Notes.ReplaceLineEndings(" / ")})" : string.Empty);
}
