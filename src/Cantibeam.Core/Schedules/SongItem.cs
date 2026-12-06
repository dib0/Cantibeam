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

    public override string Title => Song.Title;

    public void Update(Song song) => Song = song ?? throw new ArgumentNullException(nameof(song));

    public override IReadOnlyList<Slide> BuildSlides(SlideOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var sections = Song.GetSectionsInSequence();
        IReadOnlyList<SongSection>? translated = null;
        if (!string.IsNullOrEmpty(Translation) && Song.Translations.TryGetValue(Translation, out var tlyrics))
        {
            translated = LyricsParser.ApplySequence(LyricsParser.Parse(tlyrics), Song.Sequence);
        }

        var footer = options.ShowSongFooter ? BuildFooter(options) : [];
        var slides = new List<Slide>(sections.Count);
        for (var s = 0; s < sections.Count; s++)
        {
            var section = sections[s];
            var lines = options.CapitaliseFirstLetter ? section.Lines.Select(Capitalise).ToArray() : section.Lines;
            var translationLines = translated is not null && s < translated.Count ? translated[s].Lines : [];
            var chunks = SplitEvenly(lines, options.MaxLinesPerSlide).ToArray();
            var tChunks = SplitEvenly(translationLines, chunks.Length == 1 ? 0 : (int)Math.Ceiling(translationLines.Count / (double)chunks.Length)).ToArray();
            for (var c = 0; c < chunks.Length; c++)
            {
                var label = string.IsNullOrEmpty(section.Title) ? $"Part {s + 1}" : section.Title;
                if (chunks.Length > 1)
                {
                    label += $" ({c + 1}/{chunks.Length})";
                }

                slides.Add(new Slide
                {
                    Label = label,
                    Lines = chunks[c],
                    TranslationLines = c < tChunks.Length ? tChunks[c] : [],
                    FooterLines = footer,
                });
            }
        }

        return slides;
    }

    private string[] BuildFooter(SlideOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.ChurchCcliNumber))
        {
            var author = Song.Author + (string.IsNullOrWhiteSpace(Song.Ccli) ? string.Empty : $" ({Song.Ccli})");
            return [Song.Title, author.Trim()];
        }

        var first = $"\"{Song.Title}\"" + (string.IsNullOrWhiteSpace(Song.Author) ? string.Empty : $" by {Song.Author}");
        var lines = new List<string> { first };
        var copyright = Song.Copyright.Trim();
        if (copyright.Length > 0)
        {
            lines.Add(copyright.StartsWith('©') ? copyright : "©" + copyright);
        }

        lines.Add($"CCLI licence #{options.ChurchCcliNumber}");
        return [.. lines];
    }

    private static string Capitalise(string line) =>
        line.Length > 0 && char.IsLower(line[0]) ? char.ToUpper(line[0], System.Globalization.CultureInfo.CurrentCulture) + line[1..] : line;
}
