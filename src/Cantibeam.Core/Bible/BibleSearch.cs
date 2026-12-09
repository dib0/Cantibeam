using System.Globalization;
using System.Text;

namespace Cantibeam.Core.Bible;

/// <summary>A verse that contains the searched words.</summary>
public sealed record BibleSearchHit(BibleBook Book, int Chapter, int Verse, string Text)
{
    /// <summary>The reference to type for this verse, such as "John 3:16".</summary>
    public string Reference => $"{Book.Name} {Chapter}:{Verse}";

    public override string ToString() => $"{Reference}  {Text}";
}

/// <summary>Finds verses by their words, ignoring case and accents: every word must be in the verse.</summary>
public static class BibleSearch
{
    /// <summary>Words shorter than this are too common to search on their own.</summary>
    public const int MinimumLength = 3;

    /// <summary>Whether <paramref name="query"/> has enough letters to search for (Chinese characters count double).</summary>
    public static bool IsSearchable(string? query) =>
        Schedules.BiblePassageItem.DisplayLength(Normalise(query ?? string.Empty).Replace(" ", string.Empty, StringComparison.Ordinal)) >= MinimumLength;

    /// <summary>
    /// The verses of <paramref name="bible"/> that contain every word of <paramref name="query"/> (a word matches the
    /// start of a word in the verse, so "love" finds "loved"), in Bible order, at most <paramref name="limit"/>.
    /// </summary>
    public static IReadOnlyList<BibleSearchHit> Find(Bible bible, string query, int limit = 200, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bible);
        var words = Normalise(query ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0 || !IsSearchable(query))
        {
            return [];
        }

        var hits = new List<BibleSearchHit>();
        foreach (var book in bible.Books)
        {
            foreach (var chapter in book.Chapters)
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (var verse in chapter.Verses)
                {
                    var text = " " + Normalise(verse.Text);
                    if (words.All(w => text.Contains(WithoutSpaces(w) ? w : " " + w, StringComparison.Ordinal)))
                    {
                        hits.Add(new BibleSearchHit(book, chapter.Number, verse.Number, verse.Text));
                        if (hits.Count >= limit)
                        {
                            return hits;
                        }
                    }
                }
            }
        }

        return hits;
    }

    // Chinese, Japanese and similar scripts do not put spaces between words: their words match anywhere.
    private static bool WithoutSpaces(string word) => CharUnicodeInfo.GetUnicodeCategory(word[0]) == UnicodeCategory.OtherLetter;

    // Lower case without accents, and punctuation as spaces, so words can be found at their start.
    private static string Normalise(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            switch (CharUnicodeInfo.GetUnicodeCategory(c))
            {
                case UnicodeCategory.NonSpacingMark:
                    break;
                case UnicodeCategory.LowercaseLetter or UnicodeCategory.UppercaseLetter or UnicodeCategory.TitlecaseLetter or UnicodeCategory.OtherLetter or UnicodeCategory.DecimalDigitNumber:
                    builder.Append(char.ToLowerInvariant(c));
                    break;
                default:
                    builder.Append(' ');
                    break;
            }
        }

        return builder.ToString();
    }
}
