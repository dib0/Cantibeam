using System.Text.RegularExpressions;
using Cantibeam.Core;
using Cantibeam.Core.Songs;

namespace Cantibeam.Import.Songs.Formats;

/// <summary>
/// Songs downloaded from CCLI SongSelect: the lyrics file (.usr, "SongSelect Import File") and the lyrics as text
/// (.txt, with the CCLI song number, authors and copyright at the bottom). Both keep the CCLI number, so the song
/// usage report can name it.
/// </summary>
public sealed partial class SongSelectFormat : FileSongFormat
{
    public override string Key => "songselect";

    public override string Name => CoreText.T("CCLI SongSelect (.usr or .txt)");

    public override string Hint => CoreText.T("Pick one or more files downloaded from SongSelect: the lyrics file (.usr) or the lyrics as text (.txt).");

    public override IReadOnlyList<string> Patterns { get; } = ["*.usr", "*.txt"];

    // "Verse", "Verse 2", "Chorus 1", "Pre-Chorus", "Tag", "Misc 3", in any case, alone on a line.
    [GeneratedRegex(@"^(verse|chorus|pre-chorus|prechorus|bridge|tag|intro|outro|ending|interlude|instrumental|vamp|misc|refrain|coda|turnaround|channel)(\s+\d+[a-z]?)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SectionHeading();

    [GeneratedRegex(@"^CCLI\s+Song\s*#\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SongNumber();

    protected override async Task<IReadOnlyList<Song>> ReadFileAsync(string path, CancellationToken cancellationToken)
    {
        var text = await ImportText.ReadAsync(path, cancellationToken).ConfigureAwait(false);
        return [Parse(text)];
    }

    /// <summary>Reads either SongSelect format, told apart by their contents.</summary>
    public static Song Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        text = text.ReplaceLineEndings("\n").TrimStart((char)0xFEFF);
        return text.TrimStart().StartsWith('[') ? ParseUsr(text) : ParseText(text);
    }

    /// <summary>
    /// The .usr lyrics file: an ini file whose [S A&lt;number&gt;] section has Title=, Author= (names separated by |),
    /// Copyright=, Keys=, Fields= (section names separated by /t) and Words= (sections separated by /t, lines by /n).
    /// </summary>
    public static Song ParseUsr(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? number = null;
        var inSong = false;
        foreach (var raw in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                var header = line[1..^1].Trim();
                inSong = header.StartsWith("S ", StringComparison.OrdinalIgnoreCase);
                if (inSong)
                {
                    number = new string([.. header[2..].Where(char.IsDigit)]);
                }

                continue;
            }

            var equals = line.IndexOf('=', StringComparison.Ordinal);
            if (inSong && equals > 0)
            {
                values.TryAdd(line[..equals].Trim(), line[(equals + 1)..]);
            }
        }

        if (!values.TryGetValue("Title", out var title) || !values.TryGetValue("Words", out var words))
        {
            throw new InvalidDataException(CoreText.T("Not a SongSelect lyrics file."));
        }

        var fields = values.TryGetValue("Fields", out var f) ? f.Split("/t") : [];
        var sections = words.Split("/t").Select((body, i) =>
            (Title: i < fields.Length ? fields[i].Trim() : string.Empty,
             Lines: (IEnumerable<string>)body.Split("/n").Select(l => l.Trim())));
        return new Song
        {
            Title = title.Trim(),
            Author = Authors(values.GetValueOrDefault("Author", string.Empty)),
            Copyright = values.GetValueOrDefault("Copyright", string.Empty).Replace("/t", ", ", StringComparison.Ordinal).Trim(),
            Ccli = number ?? string.Empty,
            Key = values.GetValueOrDefault("Keys", string.Empty).Split("/t")[0].Trim(),
            Lyrics = ImportText.JoinSections(sections),
        };
    }

    /// <summary>
    /// The lyrics as text: the title on the first line, sections each under their name, then the CCLI song number,
    /// the authors, the copyright and SongSelect's terms of use.
    /// </summary>
    public static Song ParseText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var lines = text.ReplaceLineEndings("\n").Split('\n').Select(l => l.TrimEnd()).ToList();
        var footer = lines.FindIndex(l => SongNumber().IsMatch(l.Trim()));
        if (footer < 0)
        {
            throw new InvalidDataException(CoreText.T("Not a SongSelect text file: it has no CCLI song number."));
        }

        var body = lines[..footer];
        var first = body.FindIndex(l => l.Trim().Length > 0);
        var song = new Song
        {
            Title = first >= 0 ? body[first].Trim() : string.Empty,
            Ccli = SongNumber().Match(lines[footer].Trim()).Groups[1].Value,
        };

        // The footer: authors, then copyright lines, then the terms of use and the licence number.
        var copyright = new List<string>();
        foreach (var line in lines[(footer + 1)..].Select(l => l.Trim()).Where(l => l.Length > 0))
        {
            if (line.StartsWith("For use solely", StringComparison.OrdinalIgnoreCase) || line.StartsWith("CCLI Licen", StringComparison.OrdinalIgnoreCase)
                || line.Contains("www.ccli.com", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (song.Author.Length == 0 && copyright.Count == 0 && !line.StartsWith('©') && !line.StartsWith("(c)", StringComparison.OrdinalIgnoreCase))
            {
                song.Author = Authors(line);
            }
            else
            {
                copyright.Add(line.TrimStart('©').Trim());
            }
        }

        song.Copyright = string.Join(", ", copyright);

        // The sections: a heading line, or a blank line, starts a new one.
        var sections = new List<(string Title, List<string> Lines)>();
        (string Title, List<string> Lines)? current = null;
        foreach (var line in body.Skip(first + 1))
        {
            var trimmed = line.Trim();
            if (SectionHeading().IsMatch(trimmed))
            {
                current = (Titled(trimmed), []);
                sections.Add(current.Value);
            }
            else if (trimmed.Length == 0)
            {
                if (current is { Lines.Count: > 0 })
                {
                    current = null;
                }
            }
            else
            {
                if (current is null)
                {
                    current = (string.Empty, []);
                    sections.Add(current.Value);
                }

                current.Value.Lines.Add(trimmed);
            }
        }

        song.Lyrics = ImportText.JoinSections(sections.Select(s => (s.Title, (IEnumerable<string>)s.Lines)));
        return song;
    }

    // SongSelect separates authors with " | " (older lyrics files with /t).
    private static string Authors(string value) =>
        string.Join(", ", value.Replace("/t", "|", StringComparison.Ordinal).Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    // "VERSE 1" and "verse 1" as "Verse 1".
    private static string Titled(string heading) =>
        string.Join(' ', heading.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => w.Length == 0 ? w : char.ToUpperInvariant(w[0]) + w[1..].ToLowerInvariant()));
}
