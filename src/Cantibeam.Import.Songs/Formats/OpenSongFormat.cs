using System.Text.RegularExpressions;
using System.Xml.Linq;
using Cantibeam.Core;
using Cantibeam.Core.Songs;

namespace Cantibeam.Import.Songs.Formats;

/// <summary>
/// OpenSong song files (XML, usually without an extension): title, author, copyright, CCLI number, key, capo,
/// hymn number and the presentation order, with lyrics in OpenSong's own layout. [V1] starts a section, a line
/// starting with "." holds chords and one starting with " " the words under them, ";" is a comment, and
/// numbered lines ("1 Amazing grace") put several verses in one section. "|" and "||" split slides and are
/// left out, so the lyrics read as plain lines.
/// </summary>
public sealed partial class OpenSongFormat : FileSongFormat
{
    public override string Key => "opensong";

    public override string Name => "OpenSong";

    public override string Hint => CoreText.T("Pick one or more OpenSong song files, from the Songs folder of OpenSong's data folder.");

    // OpenSong song files have no extension, so every file can be picked.
    public override IReadOnlyList<string> Patterns { get; } = ["*.*", "*.xml"];

    [GeneratedRegex(@"^\[(?<code>[^\]]+)\]\s*$")]
    private static partial Regex SectionLine();

    [GeneratedRegex(@"^(?<number>[1-9])(?<rest>.*)$")]
    private static partial Regex NumberedLine();

    protected override async Task<IReadOnlyList<Song>> ReadFileAsync(string path, CancellationToken cancellationToken) =>
        [Parse(await ImportText.LoadXmlAsync(path, cancellationToken).ConfigureAwait(false))];

    public static Song Parse(XDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var root = document.Root;
        if (root is null || root.Name.LocalName != "song")
        {
            throw new InvalidDataException(CoreText.T("This is not an OpenSong song file."));
        }

        string Text(string name) => root.Element(name)?.Value.Trim() ?? string.Empty;
        var song = new Song
        {
            Title = Text("title"),
            Author = Text("author"),
            Copyright = Text("copyright"),
            Ccli = Text("ccli"),
            Key = Text("key"),
            Capo = Text("capo"),
            SongNumber = Text("hymn_number"),
            Notes = Text("user1"),
        };

        var (sections, codes) = Sections(Text("lyrics"));
        song.Lyrics = ImportText.JoinSections(sections.Select(s => (s.Title, (IEnumerable<string>)s.Lines)));
        var order = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (code, title) in codes)
        {
            order.TryAdd(code, title);
        }

        song.Sequence = ImportText.Sequence(Text("presentation"), order);
        return song;
    }

    /// <summary>The sections of OpenSong lyrics, and which title each section code ("V1", "C") got.</summary>
    internal static (List<(string Title, List<string> Lines)> Sections, List<(string Code, string Title)> Codes) Sections(string lyrics)
    {
        var sections = new List<(string Title, List<string> Lines)>();
        var codes = new List<(string Code, string Title)>();
        var code = "V";
        List<string>? plain = null;
        var numbered = new SortedDictionary<int, List<string>>();
        string? chords = null;
        var chordsForNumbers = false;

        void Finish()
        {
            if (plain is { Count: > 0 })
            {
                var title = Title(code);
                sections.Add((title, plain));
                codes.Add((code, title));
            }

            foreach (var (number, lines) in numbered)
            {
                // [V] with numbered lines is Verse 1, Verse 2...; [V1] with "1" and "2" lines becomes V1 and V2 too.
                var letters = new string([.. code.TakeWhile(char.IsLetter)]);
                var title = Title(letters + number.ToString(System.Globalization.CultureInfo.InvariantCulture));
                sections.Add((title, lines));
                codes.Add((letters + number.ToString(System.Globalization.CultureInfo.InvariantCulture), title));
            }

            plain = null;
            numbered.Clear();
            chords = null;
        }

        foreach (var raw in lyrics.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            if (SectionLine().Match(raw.Trim()) is { Success: true } section)
            {
                Finish();
                code = section.Groups["code"].Value.Trim();
                continue;
            }

            if (raw.StartsWith(';'))
            {
                continue;
            }

            if (raw.StartsWith('.'))
            {
                chords = raw[1..].TrimEnd();
                chordsForNumbers = false;
                continue;
            }

            var line = raw;
            List<string> target;
            if (NumberedLine().Match(line) is { Success: true } number)
            {
                var n = number.Groups["number"].Value[0] - '0';
                if (!numbered.TryGetValue(n, out target!))
                {
                    numbered[n] = target = [];
                }

                line = number.Groups["rest"].Value;
            }
            else
            {
                target = plain ??= [];
                line = line.StartsWith(' ') ? line[1..] : line;
            }

            line = Clean(line);
            if (line.Length == 0 && target.Count == 0)
            {
                continue;
            }

            var isNumbered = !ReferenceEquals(target, plain);
            if (chords is not null && !isNumbered && chordsForNumbers)
            {
                chords = null; // those chords belonged to the numbered verses above
            }

            if (chords is not null)
            {
                // Chords stay above the line they belong to; every numbered verse gets them.
                target.Add(chords);
                chordsForNumbers = isNumbered;
                if (!isNumbered)
                {
                    chords = null;
                }
            }

            target.Add(line);
        }

        Finish();
        return (sections, codes);
    }

    // "|" and "||" mark slide and line breaks for OpenSong's own screens; "_" joins a word to a long chord.
    private static string Clean(string line) =>
        line.Replace("||", " ", StringComparison.Ordinal).Replace('|', ' ').Replace("_", string.Empty, StringComparison.Ordinal).TrimEnd();

    private static string Title(string code)
    {
        var name = ImportText.SectionName(code);
        return name.Length == 1 ? name.ToUpperInvariant() : name;
    }
}
