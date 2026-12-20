using Cantibeam.Core.Lyrics;
using Cantibeam.Core.Songs;

namespace Cantibeam.Core.Schedules;

/// <summary>A song in the schedule. Holds a snapshot so later library edits do not change a running service.</summary>
public sealed class SongItem(Song song) : ScheduleItem
{
    public Song Song { get; private set; } = song ?? throw new ArgumentNullException(nameof(song));

    /// <summary>Name of the translation to show under the main lyrics, if any.</summary>
    public string? Translation { get; set; }

    public override ScheduleItemKind Kind => ScheduleItemKind.Song;

    /// <summary>A PDF or picture with the sheet music, when one was chosen.</summary>
    public string? SheetMusic { get; set; }

    /// <summary>Shows the sheet music instead of the words.</summary>
    public bool ShowSheetMusic { get; set; }

    /// <summary>The sheet music cut into slides, as pictures; empty until the program made them.</summary>
    public IReadOnlyList<string> SheetPages { get; set; } = [];

    public override IReadOnlyList<string> Files => ShowSheetMusic && SheetMusic is { Length: > 0 } sheet ? [sheet] : [];

    /// <summary>
    /// The verses to sing in this service, such as "1, 3, 5"; null sings the whole song in its own order. The song in
    /// the library keeps all its verses.
    /// </summary>
    public string? Verses
    {
        get;
        set
        {
            var verses = VerseSelection.Parse(value) is { } numbers ? VerseSelection.Format(numbers) : null;
            if (!string.Equals(field, verses, StringComparison.Ordinal))
            {
                field = verses;
                OnPropertyChanged(nameof(Verses));
                OnPropertyChanged(nameof(Title));
            }
        }
    }

    /// <summary>The song's title, with the chosen verses: "Psalm 42: 1, 3, 5".</summary>
    public override string Title => Verses is null ? Song.Title : $"{Song.Title}: {Verses}";

    /// <summary>The sections shown, in order: the song's sequence, then the chosen verses.</summary>
    public IReadOnlyList<SongSection> SectionsShown() => VerseSelection.Apply(Song.GetSectionsInSequence(), VerseSelection.Parse(Verses));

    public void Update(Song song) => Song = song ?? throw new ArgumentNullException(nameof(song));

    public override IReadOnlyList<Slide> BuildSlides(SlideOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (ShowSheetMusic)
        {
            return SheetPages.Count == 0
                ? [new Slide { Label = Title, Lines = [Title, Problem ?? CoreText.T("Preparing the slides...")], IsProse = true }]
                : [.. SheetPages.Select((page, i) => new Slide { Label = CoreText.F("Sheet {0}", i + 1), ImagePath = page })];
        }

        var sections = SectionsShown();
        IReadOnlyList<SongSection>? translated = null;
        if (!string.IsNullOrEmpty(Translation) && Song.Translations.TryGetValue(Translation, out var tlyrics))
        {
            translated = VerseSelection.Apply(LyricsParser.ApplySequence(LyricsParser.Parse(tlyrics), Song.Sequence), VerseSelection.Parse(Verses));
        }

        var footer = options.ShowSongFooter ? BuildFooter(options) : [];
        var slides = new List<Slide>(sections.Count);
        var labels = SlideLabels(sections, options.MaxLinesPerSlide);
        for (var s = 0; s < sections.Count; s++)
        {
            var section = sections[s];
            var lines = options.CapitaliseFirstLetter ? section.Lines.Select(Capitalise).ToArray() : section.Lines;
            var translationLines = translated is not null && s < translated.Count ? translated[s].Lines : [];
            var chunks = SplitEvenly(lines, options.MaxLinesPerSlide).ToArray();
            var chords = section.LineChords.Count == lines.Count ? section.LineChords : [.. lines.Select(_ => string.Empty)];
            var chordChunks = SplitEvenly(chords, options.MaxLinesPerSlide).ToArray();
            // Translated lines are shown line by line under the lyrics: with as many lines as the original, each
            // slide takes exactly the translations of its own lines.
            var tChunks = translationLines.Count == lines.Count
                ? SplitLike(translationLines, chunks)
                : SplitEvenly(translationLines, chunks.Length == 1 ? 0 : (int)Math.Ceiling(translationLines.Count / (double)chunks.Length)).ToArray();
            var line = 0;
            for (var c = 0; c < chunks.Length; c++)
            {
                var (first, next) = (line, line + chunks[c].Count);
                line = next;
                slides.Add(new Slide
                {
                    Label = labels[slides.Count],
                    Lines = chunks[c],
                    ChordLines = chordChunks[c].Any(l => l.Length > 0) ? chordChunks[c] : [],
                    TranslationLines = c < tChunks.Length ? tChunks[c] : [],
                    Notes = string.Join('\n', section.Comments.Where(n => n.Line >= first && (n.Line < next || c == chunks.Length - 1)).Select(n => n.Text)),
                    FooterLines = options.SongFooterFirstSlideOnly && slides.Count > 0 ? [] : footer,
                });
            }
        }

        return slides;
    }

    /// <summary>
    /// Title, author, copyright and CCLI numbers, as CCLI's licence terms ask (Quelea #222). With a church
    /// licence number the reporting format "Title" by Author / © ... / CCLI song # · CCLI licence # is used.
    /// </summary>
    private string[] BuildFooter(SlideOptions options)
    {
        var copyright = Song.Copyright.Trim();
        if (copyright.Length > 0 && !copyright.StartsWith('©'))
        {
            copyright = "© " + copyright;
        }

        // "Opwekking 733 · Title", unless the title already says it ("Psalm 42").
        var reference = Song.Reference;
        var prefix = reference.Length == 0 || SongReference.TitleHasNumber(Song.Title, reference) ? string.Empty : reference + " · ";
        var songNumber = Song.Ccli.Trim();
        if (string.IsNullOrWhiteSpace(options.ChurchCcliNumber))
        {
            var author = Song.Author + (songNumber.Length == 0 ? string.Empty : $" ({songNumber})");
            return [.. new[] { prefix + Song.Title, author.Trim(), copyright }.Where(l => l.Length > 0)];
        }

        var first = prefix + $"\"{Song.Title}\"" + (string.IsNullOrWhiteSpace(Song.Author) ? string.Empty : $" by {Song.Author}");
        var lines = new List<string> { first };
        if (copyright.Length > 0)
        {
            lines.Add(copyright);
        }

        lines.Add((songNumber.Length > 0 ? $"CCLI song #{songNumber} · " : string.Empty) + $"CCLI licence #{options.ChurchCcliNumber.Trim()}");
        return [.. lines];
    }

    /// <summary>
    /// The label of every slide. A section without a title that follows a titled one continues it (a verse laid
    /// out in several blocks), so its slides are numbered on: "Verse 1 (1/3)", "Verse 1 (2/3)", "Verse 1 (3/3)".
    /// </summary>
    private static List<string> SlideLabels(IReadOnlyList<SongSection> sections, int maxLines)
    {
        var labels = new List<string>();
        var s = 0;
        while (s < sections.Count)
        {
            var end = s + 1;
            if (sections[s].Title.Length > 0)
            {
                while (end < sections.Count && sections[end].Title.Length == 0)
                {
                    end++;
                }
            }

            var name = sections[s].Title.Length > 0 ? sections[s].Title : $"Part {s + 1}";
            var parts = Enumerable.Range(s, end - s).Sum(i => SplitEvenly(sections[i].Lines, maxLines).Count());
            for (var p = 1; p <= parts; p++)
            {
                labels.Add(parts > 1 ? $"{name} ({p}/{parts})" : name);
            }

            s = end;
        }

        return labels;
    }

    private static IReadOnlyList<string>[] SplitLike(IReadOnlyList<string> lines, IReadOnlyList<string>[] chunks)
    {
        var result = new IReadOnlyList<string>[chunks.Length];
        var offset = 0;
        for (var c = 0; c < chunks.Length; c++)
        {
            result[c] = [.. lines.Skip(offset).Take(chunks[c].Count)];
            offset += chunks[c].Count;
        }

        return result;
    }

    private static string Capitalise(string line) =>
        line.Length > 0 && char.IsLower(line[0]) ? char.ToUpper(line[0], System.Globalization.CultureInfo.CurrentCulture) + line[1..] : line;
}
