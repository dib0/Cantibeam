using System.Text.RegularExpressions;
using Cantibeam.Core.Songs;

namespace Cantibeam.Core.Lyrics;

/// <summary>Splits raw lyrics (Quelea format: blank-line separated sections) into sections.</summary>
public static partial class LyricsParser
{
    [GeneratedRegex(@"\r\n|\r")]
    private static partial Regex LineEndings();

    [GeneratedRegex(@"\n[ \t]*\n(?:[ \t]*\n)*")]
    private static partial Regex SectionSeparator();

    /// <param name="lyrics">The lyrics.</param>
    /// <param name="comments">
    /// Takes comments such as {softly} out of the lines and into <see cref="SongSection.Comments"/>. Off for other text,
    /// where braces are just text.
    /// </param>
    public static IReadOnlyList<SongSection> Parse(string? lyrics, bool comments = true)
    {
        if (string.IsNullOrWhiteSpace(lyrics))
        {
            return [];
        }

        var normalised = LineEndings().Replace(lyrics, "\n").Trim('\n');
        IReadOnlyList<string> notes = [];
        if (comments)
        {
            (normalised, notes) = LyricsComments.Extract(normalised);
        }

        var note = 0;
        var waiting = new List<string>(); // Of a block with nothing else: they go with the next one.
        var sections = new List<SongSection>();
        foreach (var block in SectionSeparator().Split(normalised))
        {
            var lines = block.Split('\n');
            if (lines.Length == 0 || (lines.Length == 1 && string.IsNullOrWhiteSpace(lines[0])))
            {
                continue;
            }

            // The comments of each line. A line with nothing else is left out, and its comments go to the line after it.
            var content = new List<string>(lines.Length);
            var commentsOf = new List<(int Content, string Text)>();
            commentsOf.AddRange(waiting.Select(text => (0, text)));
            waiting.Clear();
            foreach (var line in lines)
            {
                var rest = LyricsComments.TakeMarks(line, out var count);
                commentsOf.AddRange(notes.Skip(note).Take(count).Select(text => (content.Count, text)));
                note += count;
                if (count == 0 || rest.Length > 0)
                {
                    content.Add(rest);
                }
            }

            if (content.Count == 0)
            {
                waiting.AddRange(commentsOf.Select(c => c.Text));
                continue;
            }

            lines = [.. content];
            var title = string.Empty;
            var start = 0;
            if (LineTypeChecker.IsTitle(lines[0]))
            {
                title = LineTypeChecker.StripMarkers(lines[0].Trim());
                start = 1;
            }

            var text = new List<string>(lines.Length);
            var chords = new List<string>();
            var lineChords = new List<string>(lines.Length);
            string? pending = null;
            var textOf = new int[lines.Length + 1]; // The lyric line that a line became, or stands above.
            for (var i = start; i < lines.Length; i++)
            {
                textOf[i] = text.Count;
                var line = lines[i];
                switch (LineTypeChecker.GetLineType(line))
                {
                    case LineType.Chords:
                        chords.Add(LineTypeChecker.StripMarkers(line));
                        pending = chords[^1].TrimEnd();
                        break;
                    case LineType.NonBreak:
                        text.Add(" ");
                        lineChords.Add(pending ?? string.Empty);
                        pending = null;
                        break;
                    default:
                        text.Add(LineTypeChecker.StripMarkers(line).TrimEnd());
                        lineChords.Add(pending ?? string.Empty);
                        pending = null;
                        break;
                }
            }

            if (text.Count == 0 && title.Length == 0)
            {
                continue;
            }

            textOf[lines.Length] = text.Count;
            sections.Add(new SongSection(title, text, chords)
            {
                LineChords = lineChords,
                Comments = [.. commentsOf.Select(c => (Math.Clamp(textOf[c.Content], 0, Math.Max(0, text.Count - 1)), c.Text))],
            });
        }

        if (waiting.Count > 0 && sections.Count > 0)
        {
            var last = sections[^1];
            sections[^1] = last with { Comments = [.. last.Comments, .. waiting.Select(text => (Math.Max(0, last.Lines.Count - 1), text))] };
        }

        return sections;
    }

    /// <summary>
    /// Orders sections by a sequence string such as "V1 C V2 C B C". Tokens match a section by
    /// its title initials and number ("V1" matches "Verse 1", "C" matches "Chorus"), together with the untitled
    /// blocks that follow it.
    /// Unknown tokens are ignored; an empty sequence returns the sections unchanged.
    /// </summary>
    public static IReadOnlyList<SongSection> ApplySequence(IReadOnlyList<SongSection> sections, string? sequence)
    {
        if (string.IsNullOrWhiteSpace(sequence) || sections.Count == 0)
        {
            return sections;
        }

        // A titled section takes the untitled blocks after it along: a long verse laid out in several blocks
        // ("Verse 1", two lines, blank line, two more lines) is still one section of the sequence.
        var lookup = new Dictionary<string, List<SongSection>>(StringComparer.OrdinalIgnoreCase);
        List<SongSection>? group = null;
        foreach (var section in sections)
        {
            var key = SequenceKey(section.Title);
            if (key.Length > 0)
            {
                group = lookup.ContainsKey(key) ? null : lookup[key] = [section];
            }
            else
            {
                group?.Add(section);
            }
        }

        var ordered = new List<SongSection>();
        foreach (var token in sequence.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (lookup.TryGetValue(token, out var found))
            {
                ordered.AddRange(found);
            }
        }

        return ordered.Count > 0 ? ordered : sections;
    }

    public static string SequenceKey(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }

        var parts = title.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var letters = string.Concat(parts.Where(p => !char.IsDigit(p[0])).Select(p => char.ToUpperInvariant(p[0])));
        var digits = string.Concat(parts.Where(p => char.IsDigit(p[0])));
        return letters + digits;
    }
}
