using System.Globalization;
using System.Text.RegularExpressions;

namespace Cantibeam.Core.Bible;

/// <summary>A parsed reference such as "John 3:16-18" or "1 Cor 13".</summary>
public sealed record BibleReference(string BookText, int Chapter, int? FromVerse, int? ToChapter, int? ToVerse)
{
    public override string ToString()
    {
        var s = $"{BookText} {Chapter}";
        if (FromVerse is int f)
        {
            s += $":{f}";
        }

        if (ToChapter is int tc && tc != Chapter)
        {
            s += $"-{tc}:{ToVerse}";
        }
        else if (ToVerse is int tv && tv != FromVerse)
        {
            s += $"-{tv}";
        }

        return s;
    }
}

public static partial class BibleReferenceParser
{
    // "1 John 3:16-18", "Gen 1", "Psalm 23:1-6", "John 3:16-4:2", "Rom 8.28"
    [GeneratedRegex(@"^\s*(?<book>(?:[1-3]\s*)?[^\d:.\-]+?)\s*(?<c>\d+)(?:\s*[:.]\s*(?<v>\d+))?(?:\s*[-–]\s*(?:(?<c2>\d+)\s*[:.]\s*)?(?<v2>\d+))?\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex ReferencePattern();

    public static bool TryParse(string? text, out BibleReference reference)
    {
        reference = null!;
        if (string.IsNullOrWhiteSpace(text) || text.Length > 100)
        {
            return false;
        }

        var m = ReferencePattern().Match(text);
        if (!m.Success)
        {
            return false;
        }

        var chapter = int.Parse(m.Groups["c"].Value, CultureInfo.InvariantCulture);
        int? from = m.Groups["v"].Success ? int.Parse(m.Groups["v"].Value, CultureInfo.InvariantCulture) : null;
        int? toChapter = m.Groups["c2"].Success ? int.Parse(m.Groups["c2"].Value, CultureInfo.InvariantCulture) : null;
        int? to = m.Groups["v2"].Success ? int.Parse(m.Groups["v2"].Value, CultureInfo.InvariantCulture) : null;

        // "John 3-4" means chapters 3 to 4 when no verse was given.
        if (from is null && to is not null && toChapter is null)
        {
            toChapter = to;
            to = null;
        }

        reference = new BibleReference(m.Groups["book"].Value.Trim(), chapter, from, toChapter, to);
        return true;
    }

    /// <summary>Finds a book by full name, short name, alias or unique prefix.</summary>
    public static BibleBook? FindBook(Bible bible, string bookText)
    {
        ArgumentNullException.ThrowIfNull(bible);
        var key = Normalise(bookText);
        if (key.Length == 0)
        {
            return null;
        }

        foreach (var book in bible.Books)
        {
            if (Normalise(book.Name) == key || Normalise(book.ShortName) == key)
            {
                return book;
            }
        }

        if (BookNames.Aliases.TryGetValue(key, out var aliasNumber))
        {
            return bible.GetBook(aliasNumber);
        }

        // Prefix match, against both the file's names and the English names.
        foreach (var book in bible.Books)
        {
            if (Normalise(book.Name).StartsWith(key, StringComparison.Ordinal)
                || Normalise(BookNames.English(book.Number)).StartsWith(key, StringComparison.Ordinal))
            {
                return book;
            }
        }

        return null;
    }

    /// <summary>Resolves a reference to the verses it covers.</summary>
    public static IReadOnlyList<(BibleChapter Chapter, BibleVerse Verse)> Resolve(Bible bible, BibleReference reference, out BibleBook? book)
    {
        ArgumentNullException.ThrowIfNull(reference);
        book = FindBook(bible, reference.BookText);
        if (book is null)
        {
            return [];
        }

        var result = new List<(BibleChapter, BibleVerse)>();
        var lastChapter = reference.ToChapter ?? reference.Chapter;
        for (var c = reference.Chapter; c <= lastChapter; c++)
        {
            var chapter = book.GetChapter(c);
            if (chapter is null)
            {
                continue;
            }

            var from = c == reference.Chapter ? reference.FromVerse ?? 1 : 1;
            var to = c == lastChapter
                ? reference.ToVerse ?? (reference.FromVerse is not null && reference.ToChapter is null ? reference.FromVerse.Value : int.MaxValue)
                : int.MaxValue;
            foreach (var verse in chapter.Verses)
            {
                if (verse.Number >= from && verse.Number <= to)
                {
                    result.Add((chapter, verse));
                }
            }
        }

        return result;
    }

    private static string Normalise(string s) =>
        string.Concat(s.Where(c => !char.IsWhiteSpace(c) && c != '.')).ToLower(CultureInfo.InvariantCulture);
}
