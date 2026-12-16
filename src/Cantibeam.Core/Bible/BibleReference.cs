using System.Globalization;
using System.Text.RegularExpressions;

namespace Cantibeam.Core.Bible;

/// <summary>
/// A parsed reference such as "John 3:16-18" or "1 Cor 13". A verse may be cut in half: "John 3:16a" is its first
/// part, "John 3:16b-18" starts at the second part of verse 16 and "John 3:14-16a" ends with the first part of 16.
/// </summary>
public sealed record BibleReference(string BookText, int Chapter, int? FromVerse, int? ToChapter, int? ToVerse)
{
    /// <summary>'a' or 'b' after the first verse, or null for the whole verse.</summary>
    public char? FromPart { get; init; }

    /// <summary>'a' or 'b' after the last verse, or null for the whole verse.</summary>
    public char? ToPart { get; init; }

    /// <summary>Whether the reference is one verse (whole or in part).</summary>
    public bool IsOneVerse => FromVerse is not null && (ToChapter is null || ToChapter == Chapter) && (ToVerse is null || ToVerse == FromVerse);

    public override string ToString()
    {
        var s = $"{BookText} {Chapter}";
        if (FromVerse is int f)
        {
            s += $":{f}{FromPart}";
        }

        if (ToChapter is int tc && tc != Chapter)
        {
            s += $"-{tc}:{ToVerse}{ToPart}";
        }
        else if (ToVerse is int tv && tv != FromVerse)
        {
            s += $"-{tv}{ToPart}";
        }

        return s;
    }

    /// <summary>
    /// The text of verse <paramref name="chapter"/>:<paramref name="verse"/> as this reference shows it: the first
    /// or the second part when the reference cuts that verse, otherwise the whole verse.
    /// </summary>
    public string TextOf(int chapter, int verse, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (IsOneVerse)
        {
            return (FromPart ?? ToPart) is { } part && chapter == Chapter && verse == FromVerse ? VerseParts.Part(text, part) : text;
        }

        if (FromPart == 'b' && chapter == Chapter && verse == FromVerse)
        {
            return VerseParts.Part(text, 'b');
        }

        return ToPart == 'a' && chapter == (ToChapter ?? Chapter) && verse == ToVerse ? VerseParts.Part(text, 'a') : text;
    }
}

/// <summary>Cuts a verse in two, as "16a" and "16b" do: at the punctuation nearest the middle, or else at a space.</summary>
public static class VerseParts
{
    public static (string First, string Second) Split(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        text = text.Trim();
        var middle = text.Length / 2;
        int? best = null;
        for (var i = 1; i < text.Length - 1; i++)
        {
            if (text[i] is ',' or ';' or ':' or '.' or '!' or '?' or '，' or '。' or '；' && char.IsWhiteSpace(text[i + 1])
                && (best is null || Math.Abs(i - middle) < Math.Abs(best.Value - middle)))
            {
                best = i;
            }
        }

        if (best is null)
        {
            for (var i = 1; i < text.Length - 1; i++)
            {
                if (char.IsWhiteSpace(text[i]) && (best is null || Math.Abs(i - middle) < Math.Abs(best.Value - middle)))
                {
                    best = i - 1;
                }
            }
        }

        // Text without spaces is cut in the middle when it is Chinese or Japanese; one word stays whole.
        if (best is null && Schedules.BiblePassageItem.DisplayLength(text) == text.Length)
        {
            return (text, string.Empty);
        }

        var cut = (best ?? (middle - 1)) + 1;
        return cut <= 0 || cut >= text.Length ? (text, string.Empty) : (text[..cut].Trim(), text[cut..].Trim());
    }

    /// <summary>The first ('a') or second ('b') part of a verse.</summary>
    public static string Part(string text, char part)
    {
        var (first, second) = Split(text);
        return part == 'b' ? second : first;
    }
}

public static partial class BibleReferenceParser
{
    // "1 John 3:16-18", "Gen 1", "Psalm 23:1-6", "John 3:16-4:2", "Rom 8.28"
    [GeneratedRegex(@"^\s*(?<book>(?:[1-3]\s*)?[^\d:.\-]+?)\s*(?<c>\d+)(?:\s*[:.]\s*(?<v>\d+)(?<p>[ab])?)?(?:\s*[-–]\s*(?:(?<c2>\d+)\s*[:.]\s*)?(?<v2>\d+)(?<p2>[ab])?)?\s*$", RegexOptions.CultureInvariant)]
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

        reference = new BibleReference(m.Groups["book"].Value.Trim(), chapter, from, toChapter, to)
        {
            FromPart = m.Groups["p"].Success && from is not null ? m.Groups["p"].Value[0] : null,
            ToPart = m.Groups["p2"].Success && to is not null ? m.Groups["p2"].Value[0] : null,
        };

        // "16a-16b" is the whole verse.
        if (reference.FromPart == 'a' && reference.ToPart == 'b' && reference.IsOneVerse)
        {
            reference = reference with { FromPart = null, ToPart = null };
        }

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

    /// <summary>
    /// The references written in running text, such as a transcript ("as John 3:16 says"), as this Bible names
    /// them: a book name, short name or English name followed by a chapter and verse that exist. A book's name
    /// must be written in full here, so ordinary words are not taken for books.
    /// </summary>
    public static IReadOnlyList<string> FindInText(Bible bible, string text)
    {
        ArgumentNullException.ThrowIfNull(bible);
        var found = new List<string>();
        foreach (Match m in TextReferenceRegex().Matches(text ?? string.Empty))
        {
            var key = Normalise(m.Groups["book"].Value);
            var book = bible.Books.FirstOrDefault(b => Normalise(b.Name) == key || Normalise(b.ShortName) == key || Normalise(BookNames.English(b.Number)) == key)
                ?? (BookNames.Aliases.TryGetValue(key, out var number) && key.Length > 2 ? bible.GetBook(number) : null);
            if (book is null)
            {
                continue;
            }

            var reference = $"{book.Name} {m.Groups["c"].Value}" + (m.Groups["v"].Success ? $":{m.Groups["v"].Value}" : string.Empty)
                + (m.Groups["v2"].Success ? $"-{m.Groups["v2"].Value}" : string.Empty);
            if (TryParse(reference, out var parsed) && Resolve(bible, parsed, out _).Count > 0 && !found.Contains(reference, StringComparer.OrdinalIgnoreCase))
            {
                found.Add(reference);
            }
        }

        return found;
    }

    [GeneratedRegex(@"(?<book>\b(?:[1-3]\s?)?\p{L}[\p{L}.]*)\s+(?<c>\d{1,3})(?:\s*[:.,]\s*(?<v>\d{1,3})(?:\s*[-–]\s*(?<v2>\d{1,3}))?)?\b", RegexOptions.CultureInvariant)]
    private static partial Regex TextReferenceRegex();
}
