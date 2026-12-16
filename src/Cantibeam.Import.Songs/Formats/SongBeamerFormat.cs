using Cantibeam.Core;
using System.Globalization;
using System.Text.RegularExpressions;
using Cantibeam.Core.Lyrics;
using Cantibeam.Core.Songs;

namespace Cantibeam.Import.Songs.Formats;

/// <summary>
/// SongBeamer .sng files: #key=value headers, then slides separated by "---" (new part) or "--"
/// (next slide of the same part). The first line of a part may name it ("Verse 1", "Refrain").
/// With #LangCount above 1 the languages alternate line by line; extra languages become translations.
/// </summary>
public sealed partial class SongBeamerFormat : FileSongFormat
{
    public override string Key => "songbeamer";

    public override string Name => "SongBeamer";

    public override string Hint => CoreText.T("Pick one or more SongBeamer .sng files.");

    public override IReadOnlyList<string> Patterns { get; } = ["*.sng"];

    // Part names SongBeamer offers (English and German), optionally numbered: "Verse 2", "Strophe 1a".
    [GeneratedRegex(@"^(verse|chorus|refrain|strophe|bridge|brücke|intro|outro|pre-?chorus|pre-?refrain|pre-?bridge|misc|part|teil|coda|ending|schluss|interlude|zwischenspiel|instrumental|solo|tag|vers|unbekannt|unbenannt|unknown)(\s*[0-9]+[a-z]?)?$", RegexOptions.IgnoreCase)]
    private static partial Regex PartName();

    protected override async Task<IReadOnlyList<Song>> ReadFileAsync(string path, CancellationToken cancellationToken) =>
        [Parse(await ImportText.ReadAsync(path, cancellationToken).ConfigureAwait(false))];

    public static Song Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var song = new Song();
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        var languages = 1;
        var verseOrder = string.Empty;
        var index = 0;
        for (; index < lines.Length && lines[index].StartsWith('#'); index++)
        {
            var separator = lines[index].IndexOf('=', StringComparison.Ordinal);
            if (separator < 0)
            {
                continue;
            }

            var key = lines[index][1..separator].Trim().ToLowerInvariant();
            var value = lines[index][(separator + 1)..].Trim();
            switch (key)
            {
                case "title": song.Title = value; break;
                case "author" or "melody" when song.Author.Length == 0: song.Author = value; break;
                case "(c)": song.Copyright = value; break;
                case "ccli": song.Ccli = value; break;
                case "key": song.Key = value; break;
                case "editor" or "publisher": song.Publisher = value; break;
                case "songbook":
                    // "#Songbook=Feiern & Loben / 123".
                    var slash = value.LastIndexOf('/');
                    (song.SongBook, song.SongNumber) = slash < 0 ? (value, string.Empty) : (value[..slash].Trim(), value[(slash + 1)..].Trim());
                    break;
                case "verseorder": verseOrder = value; break;
                case "langcount":
                    languages = int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? Math.Clamp(n, 1, 4) : 1;
                    break;
            }
        }

        // Slides are separated by "---" (or "--"). A slide whose first line names a part starts that part;
        // other slides continue the part before them, so the verse order still covers them.
        var parts = new List<(string Title, List<string> Lines)>();
        List<string>? current = null;
        var startOfSlide = true;
        for (; index < lines.Length; index++)
        {
            var line = lines[index].TrimEnd();
            if (line is "---" or "--")
            {
                startOfSlide = true;
                continue;
            }

            if (startOfSlide)
            {
                startOfSlide = false;
                if (PartName().IsMatch(line.Trim()))
                {
                    current = [];
                    parts.Add((line.Trim(), current));
                    continue;
                }
            }

            if (current is null)
            {
                current = [];
                parts.Add((string.Empty, current));
            }

            current.Add(line);
        }

        for (var language = 0; language < languages; language++)
        {
            var sections = parts.Select(p => (p.Title, (IEnumerable<string>)TakeLanguage(p.Lines, language, languages)));
            var lyrics = ImportText.JoinSections(sections);
            if (language == 0)
            {
                song.Lyrics = lyrics;
            }
            else if (lyrics.Length > 0)
            {
                song.Translations[$"Language {language + 1}"] = lyrics;
            }
        }

        if (verseOrder.Length > 0)
        {
            song.Sequence = string.Join(' ', verseOrder.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(LyricsParser.SequenceKey).Where(k => k.Length > 0));
        }

        return song;
    }

    /// <summary>With several languages, the lines of a slide alternate: line 1 language 1, line 2 language 2, ...</summary>
    private static List<string> TakeLanguage(List<string> lines, int language, int languages)
    {
        if (languages == 1)
        {
            return lines;
        }

        var result = new List<string>();
        var position = 0;
        foreach (var line in lines)
        {
            if (line.Length == 0)
            {
                // Slide break: languages restart.
                result.Add(string.Empty);
                position = 0;
                continue;
            }

            if (position++ % languages == language)
            {
                result.Add(line.TrimStart('#', ' '));
            }
        }

        return result;
    }
}
