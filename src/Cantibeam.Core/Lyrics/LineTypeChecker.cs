using System.Text.RegularExpressions;

namespace Cantibeam.Core.Lyrics;

/// <summary>
/// Classifies lyric lines as section titles, chord lines, non-breaking lines or normal text.
/// Ported from Quelea's LineTypeChecker so imported songs split into the same sections.
/// </summary>
public static partial class LineTypeChecker
{
    private const string ChordCharacters = "abcdefghABCDEFGH#♯♭/0123456789sumijonM+ºø";

    private static readonly string[] TitlePrefixes =
    [
        "verse", "chorus", "tag", "pre-chorus", "pre chorus", "coda", "bridge",
        "intro", "outro", "interlude", "ending",
    ];

    // Beyond Quelea: section words in other languages, so translations split too.
    // Matched as whole words only, so lyric lines like "Coronation day" stay lyrics.
    private static readonly string[] LocalisedTitleWords =
    [
        "couplet", "refrein", "brug", "strophe", "refrain", "vers", "estrofa", "coro", "puente",
        "strofa", "ritornello", "ponte",
    ];

    [GeneratedRegex(@"^(\s*(((([a-hA-H](#|b|♯|♭?)[0-9]*)|\/)*((sus|dim|º|ø|\+|maj|dom|min|m|M|aug|add)?[0-9]*){3}(#|b|♯|♭)?[0-9]*)\s*)+)$")]
    private static partial Regex ChordPattern();

    [GeneratedRegex("[xX][0-9]+")]
    private static partial Regex RepeatSuffix();

    [GeneratedRegex("[0-9]+[xX]")]
    private static partial Regex RepeatPrefix();

    public static LineType GetLineType(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (IsTitle(line))
        {
            return LineType.Title;
        }

        if (IsChords(line))
        {
            return LineType.Chords;
        }

        return IsNonBreak(line) ? LineType.NonBreak : LineType.Normal;
    }

    public static bool IsTitle(string line)
    {
        var processed = line.Trim().ToLowerInvariant()
            .Replace("{", "", StringComparison.Ordinal).Replace("}", "", StringComparison.Ordinal)
            .Replace("[", "", StringComparison.Ordinal).Replace("]", "", StringComparison.Ordinal)
            .Replace("<", "", StringComparison.Ordinal).Replace(">", "", StringComparison.Ordinal)
            .Replace("(", "", StringComparison.Ordinal).Replace(")", "", StringComparison.Ordinal);
        if (processed.EndsWith("//title", StringComparison.Ordinal))
        {
            return true;
        }

        foreach (var prefix in TitlePrefixes)
        {
            if (processed.StartsWith(prefix, StringComparison.Ordinal))
            {
                return true;
            }
        }

        foreach (var word in LocalisedTitleWords)
        {
            if (processed.StartsWith(word, StringComparison.Ordinal)
                && (processed.Length == word.Length || processed[word.Length] == ' ' || char.IsDigit(processed[word.Length])))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsChords(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return false;
        }

        if (line.EndsWith("//chords", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (line.EndsWith("//lyrics", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var check = line.Replace('-', ' ').Replace('(', ' ').Replace(')', ' ');
        check = RepeatSuffix().Replace(check, "");
        check = RepeatPrefix().Replace(check, "");
        foreach (var word in check.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!IsChord(word))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsChord(string word)
    {
        // Rule out nearly every lyric word on characters alone: far cheaper than the regex.
        foreach (var c in word)
        {
            if (!ChordCharacters.Contains(c, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return ChordPattern().IsMatch(word);
    }

    private static bool IsNonBreak(string line)
    {
        var trimmed = line.Trim();
        return trimmed == "<>" || trimmed == "\\u00A0" || (line.Length == 1 && line[0] == ' ');
    }

    /// <summary>Strips the explicit //title, //chords or //lyrics markers Quelea allows.</summary>
    public static string StripMarkers(string line)
    {
        foreach (var marker in (ReadOnlySpan<string>)["//title", "//chords", "//lyrics"])
        {
            if (line.EndsWith(marker, StringComparison.OrdinalIgnoreCase))
            {
                return line[..^marker.Length].TrimEnd();
            }
        }

        return line;
    }
}
