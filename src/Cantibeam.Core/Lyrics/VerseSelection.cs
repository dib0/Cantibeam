using System.Globalization;
using System.Text;
using Cantibeam.Core.Songs;

namespace Cantibeam.Core.Lyrics;

/// <summary>
/// The verses to sing in one service, as a liturgy writes them: "1, 3 en 5", "1-3", "2 and 4". The song in the
/// library is not changed; the schedule item shows only those verses.
/// </summary>
public static class VerseSelection
{
    // First words of a verse's title: "Verse 1", "Vers 2", "Couplet 3", "Strophe 4", "Estrofa 5".
    private static readonly HashSet<string> VerseWords = new(StringComparer.Ordinal)
    {
        "verse", "vers", "v", "couplet", "strophe", "strofe", "estrofa", "verso", "stanza", "str",
    };

    // Words between numbers: "1, 3 en 5", "2 and 4", "1 und 2", "1 et 3", "1 y 2".
    private static readonly HashSet<string> Joiners = new(StringComparer.OrdinalIgnoreCase) { "en", "and", "und", "et", "y", "e", "&" };

    /// <summary>The most verse numbers one selection names (a range "1-999" is refused beyond it).</summary>
    public const int MaxVerse = 200;

    /// <summary>
    /// The verse numbers in <paramref name="text"/>, in order without repeats; null when the text is empty or is not a
    /// list of numbers and ranges.
    /// </summary>
    public static IReadOnlyList<int>? Parse(string? text) => Parse(text, MaxVerse);

    /// <summary>The same for other numbers, up to <paramref name="max"/>.</summary>
    internal static IReadOnlyList<int>? Parse(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var numbers = new List<int>();
        var tokens = Tokens(text);
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (Joiners.Contains(token) || token == ",")
            {
                continue;
            }

            if (!int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var first) || first < 1 || first > max)
            {
                return null;
            }

            var last = first;
            if (i + 2 < tokens.Count && tokens[i + 1] == "-")
            {
                if (!int.TryParse(tokens[i + 2], NumberStyles.None, CultureInfo.InvariantCulture, out last) || last < first || last > max)
                {
                    return null;
                }

                i += 2;
            }

            for (var n = first; n <= last; n++)
            {
                if (!numbers.Contains(n))
                {
                    numbers.Add(n);
                }
            }
        }

        return numbers.Count == 0 ? null : numbers;
    }

    /// <summary>"1, 3, 5" from verse numbers: the way the choice is stored and shown.</summary>
    public static string Format(IEnumerable<int> verses) => string.Join(", ", verses);

    /// <summary>
    /// The sections to show for <paramref name="verses"/>: verses not chosen are left out, and so are the sections
    /// that follow them until the next verse (the chorus after verse 2 when verse 2 is skipped). Without any titled
    /// verse, each block counts as a verse in order (a psalm written as plain stanzas). When none of the chosen
    /// verses exists, the song is shown whole.
    /// </summary>
    public static IReadOnlyList<SongSection> Apply(IReadOnlyList<SongSection> sections, IReadOnlyList<int>? verses)
    {
        ArgumentNullException.ThrowIfNull(sections);
        if (verses is null || verses.Count == 0 || sections.Count == 0)
        {
            return sections;
        }

        var groups = Groups(sections);
        var titled = groups.Any(g => g.Verse is not null);
        var result = new List<SongSection>();
        var skipping = false;
        var anyVerse = false;
        var plain = 0;
        foreach (var (verse, members) in groups)
        {
            var number = titled ? verse : ++plain;
            if (number is { } n)
            {
                skipping = !verses.Contains(n);
                anyVerse |= !skipping;
            }

            if (!skipping)
            {
                result.AddRange(members);
            }
        }

        return anyVerse ? result : sections;
    }

    /// <summary>The verse numbers the sections have, for showing what can be chosen.</summary>
    public static IReadOnlyList<int> Available(IReadOnlyList<SongSection> sections)
    {
        ArgumentNullException.ThrowIfNull(sections);
        var groups = Groups(sections);
        return groups.Any(g => g.Verse is not null)
            ? [.. groups.Where(g => g.Verse is not null).Select(g => g.Verse!.Value).Distinct().Order()]
            : [.. Enumerable.Range(1, groups.Count)];
    }

    // A titled section with the untitled blocks after it, and its verse number when it is a verse.
    private static List<(int? Verse, List<SongSection> Members)> Groups(IReadOnlyList<SongSection> sections)
    {
        var groups = new List<(int?, List<SongSection>)>();
        foreach (var section in sections)
        {
            if (section.Title.Length == 0 && groups.Count > 0 && groups[^1].Item2[0].Title.Length > 0)
            {
                groups[^1].Item2.Add(section);
                continue;
            }

            groups.Add((VerseNumber(section.Title), [section]));
        }

        return groups;
    }

    private static int? VerseNumber(string title)
    {
        var words = title.Trim().ToLowerInvariant().Split([' ', '.', ':'], StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 2 && VerseWords.Contains(words[0]) && int.TryParse(words[1], NumberStyles.None, CultureInfo.InvariantCulture, out var n))
        {
            return n;
        }

        // "V1", "Vers1".
        if (words.Length == 1)
        {
            var letters = new string([.. words[0].TakeWhile(char.IsLetter)]);
            if (letters.Length > 0 && VerseWords.Contains(letters)
                && int.TryParse(words[0][letters.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var m))
            {
                return m;
            }
        }

        return null;
    }

    private static List<string> Tokens(string text)
    {
        var tokens = new List<string>();
        var word = new StringBuilder();
        void Flush()
        {
            if (word.Length > 0)
            {
                tokens.Add(word.ToString());
                word.Clear();
            }
        }

        foreach (var c in text)
        {
            if (char.IsLetterOrDigit(c))
            {
                // "3en5" never happens; a digit after a letter starts a new token all the same.
                if (word.Length > 0 && char.IsDigit(c) != char.IsDigit(word[^1]))
                {
                    Flush();
                }

                word.Append(c);
            }
            else
            {
                Flush();
                if (c is ',' or ';' or '-' or '–' or '&')
                {
                    tokens.Add(c is '–' ? "-" : c is ';' ? "," : c.ToString());
                }
            }
        }

        Flush();
        return tokens;
    }
}
