using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Cantibeam.Core.Songs;

/// <summary>
/// Song book references as churches write them: "Opwekking 733", "Ps. 42", "Liedboek 868", "EG 316". Used to find
/// a song by book and number, from the search box and from an imported order of service.
/// </summary>
public static partial class SongReference
{
    // Usual short forms that are not the start of the book's name.
    private static readonly Dictionary<string, string[]> Aliases = new(StringComparer.Ordinal)
    {
        ["lb"] = ["liedboek"],
        ["ps"] = ["psalm", "psalmen", "psaume", "psaumes", "salmo", "salmos"],
        ["gez"] = ["gezang", "gezangen"],
        ["opw"] = ["opwekking"],
        ["hh"] = ["hemelhoog"],
        ["jdh"] = ["johannes de heer"],
    };

    /// <summary>Well-known song books, offered when typing a book's name.</summary>
    public static IReadOnlyList<string> CommonBooks { get; } =
    [
        "Opwekking", "Liedboek", "Psalmen", "Gezangen", "Hemelhoog", "Johannes de Heer", "Weerklank", "Evangelisches Gesangbuch",
        "Feiern & Loben", "Gotteslob", "Psaumes", "Alléluia", "Arc-en-Ciel", "Himnario Bautista",
    ];

    /// <summary>A wanted book (empty for any book) and number, from text that ends in a number; null otherwise.</summary>
    public static (string Book, string Number)? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var m = ReferenceRegex().Match(text);
        return m.Success ? (m.Groups["book"].Value.Trim(), m.Groups["number"].Value) : null;
    }

    /// <summary>
    /// True when <paramref name="wanted"/> names <paramref name="book"/>: empty, the start of its name ("opw",
    /// "psalm" for "Psalmen"), its initials ("EG" for "Evangelisches Gesangbuch") or a usual short form ("lb").
    /// Accents, case, dots and spaces do not count.
    /// </summary>
    public static bool BookMatches(string? book, string? wanted)
    {
        var w = Normalise(wanted);
        if (w.Length == 0)
        {
            return true;
        }

        var b = Normalise(book);
        if (b.Length == 0)
        {
            return false;
        }

        if (b.StartsWith(w, StringComparison.Ordinal))
        {
            return true;
        }

        var words = Words(book);
        if (words.Count > 1 && string.Concat(words.Select(x => x[0])) == w)
        {
            return true;
        }

        return Aliases.TryGetValue(w, out var full) && full.Any(f => b.StartsWith(Normalise(f), StringComparison.Ordinal) || Normalise(f).StartsWith(b, StringComparison.Ordinal));
    }

    /// <summary>True when the title already holds the reference's number ("Psalm 42" for "Psalmen 42"), so showing both repeats it.</summary>
    public static bool TitleHasNumber(string? title, string? reference)
    {
        var number = Words(reference).LastOrDefault();
        return number is not null && number.Any(char.IsDigit) && Words(title).Contains(number);
    }

    /// <summary>Lower case, without accents, letters and digits only.</summary>
    private static string Normalise(string? text) => string.Concat(Words(text));

    private static List<string> Words(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var words = new List<string>();
        var word = new StringBuilder();
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsLetterOrDigit(c))
            {
                word.Append(char.ToLowerInvariant(c));
            }
            else if (word.Length > 0)
            {
                words.Add(word.ToString());
                word.Clear();
            }
        }

        if (word.Length > 0)
        {
            words.Add(word.ToString());
        }

        return words;
    }

    // Optional book words, then the number with an optional letter: "opw 733", "Ps. 42", "Gez.12a", "868".
    [GeneratedRegex(@"^\s*(?<book>[^\d]*?)[\s.:#-]*(?<number>\d{1,5}[a-zA-Z]?)\s*$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex ReferenceRegex();
}
