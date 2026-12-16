using Cantibeam.Core;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Cantibeam.Core.Lyrics;
using Cantibeam.Core.Songs;

namespace Cantibeam.Import.Songs.Formats;

/// <summary>
/// OpenLyrics XML (openlyrics.org), versions 0.8 and 0.9: exported by OpenLP, Worship Extreme,
/// Lyricue and others. Inline chords become chord lines; other languages become translations.
/// </summary>
public sealed partial class OpenLyricsFormat : FileSongFormat
{
    public override string Key => "openlyrics";

    public override string Name => CoreText.T("OpenLyrics (OpenLP export and others)");

    public override string Hint => CoreText.T("Pick one or more OpenLyrics .xml files, such as an OpenLP song export.");

    public override IReadOnlyList<string> Patterns { get; } = ["*.xml"];

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    protected override async Task<IReadOnlyList<Song>> ReadFileAsync(string path, CancellationToken cancellationToken)
    {
        var document = await ImportText.LoadXmlAsync(path, cancellationToken).ConfigureAwait(false);
        return [Parse(document)];
    }

    public static Song Parse(XDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var root = document.Root ?? throw new InvalidDataException(CoreText.T("The file is empty."));
        if (root.Name.LocalName != "song")
        {
            throw new InvalidDataException(CoreText.T("Not an OpenLyrics song."));
        }

        var ns = root.Name.Namespace;
        var properties = root.Element(ns + "properties");
        string Prop(string name) => properties?.Element(ns + name)?.Value.Trim() ?? string.Empty;

        var song = new Song
        {
            Title = properties?.Element(ns + "titles")?.Elements(ns + "title").FirstOrDefault()?.Value.Trim() ?? string.Empty,
            Author = string.Join(", ", properties?.Element(ns + "authors")?.Elements(ns + "author")
                .Where(a => (string?)a.Attribute("type") is null or "words" or "music")
                .Select(a => a.Value.Trim()).Where(a => a.Length > 0).Distinct() ?? []),
            Copyright = Prop("copyright"),
            Ccli = Prop("ccliNo"),
            Key = Prop("key"),
            Year = Prop("released"),
            Publisher = Prop("publisher"),
            Notes = string.Join("\n", properties?.Element(ns + "comments")?.Elements(ns + "comment").Select(c => c.Value.Trim()) ?? []),
        };

        // <songbooks><songbook name="Opwekking" entry="733"/></songbooks>: the first one.
        if (properties?.Element(ns + "songbooks")?.Elements(ns + "songbook").FirstOrDefault(b => !string.IsNullOrWhiteSpace((string?)b.Attribute("name"))) is { } book)
        {
            song.SongBook = ((string?)book.Attribute("name"))!.Trim();
            song.SongNumber = ((string?)book.Attribute("entry"))?.Trim() ?? string.Empty;
        }

        // Group verses by language; the first language is the main lyrics, the others translations.
        var verses = root.Element(ns + "lyrics")?.Elements(ns + "verse").ToList() ?? [];
        var languages = verses.Select(v => (string?)v.Attribute("lang") ?? string.Empty).Distinct().ToList();
        var main = languages.FirstOrDefault() ?? string.Empty;
        var codeToTitle = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var language in languages)
        {
            var sections = new List<(string, IEnumerable<string>)>();
            foreach (var verse in verses.Where(v => ((string?)v.Attribute("lang") ?? string.Empty) == language))
            {
                var code = (string?)verse.Attribute("name") ?? string.Empty;
                var title = ImportText.SectionName(code);
                codeToTitle.TryAdd(code, title);
                var lines = verse.Elements(ns + "lines").SelectMany(l => ConvertLines(l, ns));
                sections.Add((title, InlineChords.ToChordLines(lines).ToList()));
            }

            var lyrics = ImportText.JoinSections(sections);
            if (language == main)
            {
                song.Lyrics = lyrics;
            }
            else if (lyrics.Length > 0)
            {
                song.Translations[language] = lyrics;
            }
        }

        song.Sequence = ImportText.Sequence(Prop("verseOrder"), codeToTitle);
        return song;
    }

    /// <summary>Text of one &lt;lines&gt; element, with &lt;br/&gt; as line breaks and chords inline as [G].</summary>
    private static IEnumerable<string> ConvertLines(XElement lines, XNamespace ns)
    {
        var builder = new StringBuilder();
        Append(lines, builder, ns);
        return builder.ToString().Split('\n').Select(l => l.Trim());
    }

    private static void Append(XElement element, StringBuilder builder, XNamespace ns)
    {
        foreach (var node in element.Nodes())
        {
            switch (node)
            {
                case XText text:
                    // Newlines in the XML are formatting only; real line breaks are <br/>.
                    builder.Append(Whitespace().Replace(text.Value, " "));
                    break;
                case XElement { Name.LocalName: "br" }:
                    builder.Append('\n');
                    break;
                case XElement { Name.LocalName: "comment" }:
                    break;
                case XElement { Name.LocalName: "chord" } chord:
                    builder.Append('[').Append(ChordName(chord)).Append(']');
                    Append(chord, builder, ns);
                    break;
                case XElement other:
                    Append(other, builder, ns);
                    break;
            }
        }
    }

    private static string ChordName(XElement chord)
    {
        if ((string?)chord.Attribute("name") is { Length: > 0 } name)
        {
            return name.Trim();
        }

        // OpenLyrics 0.9: root, structure and bass.
        var root = (string?)chord.Attribute("root") ?? string.Empty;
        var structure = (string?)chord.Attribute("structure") ?? string.Empty;
        var bass = (string?)chord.Attribute("bass");
        structure = structure switch
        {
            "" or "dom" or "maj" => string.Empty,
            "min" => "m",
            _ => structure.Replace("min", "m", StringComparison.Ordinal).Replace("dom", string.Empty, StringComparison.Ordinal),
        };
        return root + structure + (string.IsNullOrEmpty(bass) ? string.Empty : "/" + bass);
    }
}
