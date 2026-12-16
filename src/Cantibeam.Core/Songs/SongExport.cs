using System.Globalization;
using System.Text;
using System.Xml.Linq;
using Cantibeam.Core.Lyrics;

namespace Cantibeam.Core.Songs;

/// <summary>The open formats songs can be exported in.</summary>
public enum SongExportFormat
{
    OpenLyrics,
    ChordPro,
}

/// <summary>
/// Writes songs in open formats other programs read: OpenLyrics XML (OpenLP, and the format of the OpenLyrics
/// standard) and ChordPro (chord apps and song books). Chords go inline as [G]; Cantibeam reads both back.
/// </summary>
public static class SongExport
{
    private static readonly XNamespace Ns = "http://openlyrics.info/namespace/2009/song";

    /// <summary>The song as an OpenLyrics 0.9 document, with its translations as verses in their own language.</summary>
    public static XDocument ToOpenLyrics(Song song, DateTimeOffset? modified = null)
    {
        ArgumentNullException.ThrowIfNull(song);
        var sections = LyricsParser.Parse(song.Lyrics);
        var codes = Codes(sections);
        var properties = new XElement(Ns + "properties",
            new XElement(Ns + "titles", new XElement(Ns + "title", song.Title)));
        var authors = song.Author.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (authors.Length > 0)
        {
            properties.Add(new XElement(Ns + "authors", authors.Select(a => new XElement(Ns + "author", a))));
        }

        void Add(string name, string value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                properties.Add(new XElement(Ns + name, value.Trim()));
            }
        }

        Add("copyright", song.Copyright);
        Add("ccliNo", song.Ccli);
        Add("released", song.Year);
        Add("publisher", song.Publisher);
        Add("key", song.Key);
        if (!string.IsNullOrWhiteSpace(song.SongBook))
        {
            var book = new XElement(Ns + "songbook", new XAttribute("name", song.SongBook.Trim()));
            if (!string.IsNullOrWhiteSpace(song.SongNumber))
            {
                book.Add(new XAttribute("entry", song.SongNumber.Trim()));
            }

            properties.Add(new XElement(Ns + "songbooks", book));
        }

        Add("verseOrder", VerseOrder(song.Sequence, sections, codes));
        if (!string.IsNullOrWhiteSpace(song.Notes))
        {
            properties.Add(new XElement(Ns + "comments", song.Notes.Split('\n').Where(n => n.Trim().Length > 0).Select(n => new XElement(Ns + "comment", n.Trim()))));
        }

        var lyrics = new XElement(Ns + "lyrics", Verses(sections, codes, null));
        foreach (var (language, text) in song.Translations.Where(t => !string.IsNullOrWhiteSpace(t.Value)).OrderBy(t => t.Key, StringComparer.Ordinal))
        {
            var translated = LyricsParser.Parse(text);
            lyrics.Add(Verses(translated, Codes(translated), language));
        }

        return new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement(Ns + "song",
                new XAttribute("version", "0.9"),
                new XAttribute("createdIn", "Cantibeam"),
                new XAttribute("modifiedDate", (modified ?? song.Modified).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture)),
                properties,
                lyrics));
    }

    private static IEnumerable<XElement> Verses(IReadOnlyList<SongSection> sections, List<string> codes, string? language)
    {
        for (var s = 0; s < sections.Count; s++)
        {
            var section = sections[s];
            var lines = new XElement(Ns + "lines");
            for (var l = 0; l < section.Lines.Count; l++)
            {
                if (l > 0)
                {
                    lines.Add(new XElement(Ns + "br"));
                }

                var chords = l < section.LineChords.Count ? section.LineChords[l] : string.Empty;
                AddInline(lines, chords.Length > 0 ? InlineChords.Merge(chords, section.Lines[l]) : section.Lines[l]);
            }

            var verse = new XElement(Ns + "verse", new XAttribute("name", codes[s]));
            if (language is not null)
            {
                verse.Add(new XAttribute("lang", language));
            }

            verse.Add(lines);
            yield return verse;
        }
    }

    // A line with [G] chords as text and <chord name="G"/> elements.
    private static void AddInline(XElement lines, string line)
    {
        var i = 0;
        while (i < line.Length)
        {
            var open = line.IndexOf('[', i);
            var close = open < 0 ? -1 : line.IndexOf(']', open + 1);
            if (close < 0)
            {
                lines.Add(new XText(line[i..]));
                return;
            }

            if (open > i)
            {
                lines.Add(new XText(line[i..open]));
            }

            lines.Add(new XElement(Ns + "chord", new XAttribute("name", line[(open + 1)..close])));
            i = close + 1;
        }
    }

    /// <summary>OpenLyrics verse names: v1, c, b, p... for the usual section titles, the title itself otherwise.</summary>
    private static List<string> Codes(IReadOnlyList<SongSection> sections)
    {
        var codes = new List<string>(sections.Count);
        var untitled = 0;
        foreach (var section in sections)
        {
            var title = section.Title.Trim();
            if (title.Length == 0)
            {
                codes.Add("v" + (++untitled).ToString(CultureInfo.InvariantCulture));
                continue;
            }

            var words = title.Split(' ', 2, StringSplitOptions.TrimEntries);
            var letter = words[0].ToLowerInvariant() switch
            {
                "verse" => "v",
                "chorus" => "c",
                "bridge" => "b",
                "pre-chorus" or "prechorus" => "p",
                "intro" => "i",
                "ending" => "e",
                "tag" => "t",
                _ => null,
            };
            codes.Add(letter is not null && (words.Length == 1 || words[1].All(char.IsLetterOrDigit)) ? letter + (words.Length > 1 ? words[1].ToLowerInvariant() : string.Empty) : title);
        }

        return codes;
    }

    // The song's sequence (V1 C V2 C) in verse names (v1 c v2 c).
    private static string VerseOrder(string sequence, IReadOnlyList<SongSection> sections, List<string> codes)
    {
        if (string.IsNullOrWhiteSpace(sequence))
        {
            return string.Empty;
        }

        var byKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var s = 0; s < sections.Count; s++)
        {
            byKey.TryAdd(LyricsParser.SequenceKey(sections[s].Title), codes[s]);
        }

        return string.Join(' ', sequence.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries)
            .Select(token => byKey.TryGetValue(token, out var code) ? code : null)
            .Where(code => code is not null && !code.Contains(' ', StringComparison.Ordinal)));
    }

    /// <summary>The song as a ChordPro file, sections in the order they are written, chords inline.</summary>
    public static string ToChordPro(Song song)
    {
        ArgumentNullException.ThrowIfNull(song);
        var text = new StringBuilder();
        void Meta(string name, string value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                text.Append('{').Append(name).Append(": ").Append(value.Trim().Replace('\n', ' ').Replace("}", ")", StringComparison.Ordinal)).Append("}\n");
            }
        }

        Meta("title", song.Title);
        Meta("artist", song.Author);
        Meta("copyright", song.Copyright);
        Meta("ccli", song.Ccli);
        Meta("key", song.Key);
        Meta("capo", song.Capo);
        Meta("year", song.Year);
        foreach (var section in LyricsParser.Parse(song.Lyrics))
        {
            var title = section.Title.Trim().Replace("}", ")", StringComparison.Ordinal);
            var kind = title.StartsWith("Chorus", StringComparison.OrdinalIgnoreCase) ? "chorus"
                : title.StartsWith("Bridge", StringComparison.OrdinalIgnoreCase) ? "bridge"
                : "verse";
            text.Append('\n').Append("{start_of_").Append(kind).Append(title.Length > 0 ? ": " + title : string.Empty).Append("}\n");
            for (var l = 0; l < section.Lines.Count; l++)
            {
                var chords = l < section.LineChords.Count ? section.LineChords[l] : string.Empty;
                var line = chords.Length > 0 ? InlineChords.Merge(chords, section.Lines[l]) : section.Lines[l];
                text.Append(line).Append('\n');
            }

            text.Append("{end_of_").Append(kind).Append("}\n");
        }

        return text.ToString();
    }

    /// <summary>A file name for the song: its title (and author) without characters file systems refuse.</summary>
    public static string FileName(Song song, string extension)
    {
        ArgumentNullException.ThrowIfNull(song);
        var name = string.IsNullOrWhiteSpace(song.Author) ? song.Title : $"{song.Title} ({song.Author})";
        var invalid = Path.GetInvalidFileNameChars().Concat(['<', '>', ':', '"', '/', '\\', '|', '?', '*']).ToHashSet();
        var safe = new string([.. name.Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c)]).Trim().TrimEnd('.');
        if (safe.Length > 100)
        {
            safe = safe[..100].TrimEnd();
        }

        return (safe.Length == 0 ? "song" : safe) + extension;
    }
}
