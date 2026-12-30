using System.Text;
using System.Text.RegularExpressions;

namespace Cantibeam.Core.Lyrics;

/// <summary>A word that was written differently from the word list, and how often it was corrected.</summary>
public sealed record WordFix(string From, string To, int Times);

/// <summary>
/// The words a church writes one way, such as "God", "Heer" and "U" with a capital: a standard list, with the
/// church's own words added. Lyrics are checked against it, and words written differently are corrected.
/// </summary>
/// <remarks>
/// The own words are text with one entry per line: a word or a few words as they should be written ("Vader",
/// "Heilige Geest"), "wrong = right" for another spelling ("hallelujah = halleluja"), or a word of the standard
/// list with a minus sign before it to leave that one out ("-U").
/// </remarks>
public sealed partial class WordList
{
    /// <summary>The most text the own words take.</summary>
    public const int MaxLength = 4000;

    // Only words that mean the same wherever they stand in a song: "Hij", "Zijn", "Vader" or "King" are left to the church.
    // These are names, and names are the same word in a song of any language.
    private static readonly string[] Names =
    [
        // Dutch
        "God", "Heer", "Jezus", "Christus", "Heiland", "Messias", "Heilige Geest",
        // English
        "Lord", "Jesus", "Christ", "Messiah", "Saviour", "Savior", "Holy Spirit", "Holy Ghost",
        // German
        "Gott", "Herr", "Heiliger Geist", "Heiligen Geist",
        // French
        "Dieu", "Seigneur", "Jésus", "Saint-Esprit", "Esprit Saint",
        // Spanish
        "Dios", "Señor", "Jesús", "Cristo", "Jesucristo", "Mesías", "Espíritu Santo",
        // Names in any language
        "Immanuel", "Emmanuel", "Jahweh", "Yahweh", "Jehovah", "Jehova",
    ];

    // Short words that are a pronoun in one language and something else in another ("u" is "or" in Spanish, "i" is
    // "and" or "the" in others), so they are in the list of a church with that language only.
    private static readonly (string Language, string[] Words)[] OfOneLanguage =
    [
        ("nl", ["U", "Uw"]),
        ("en", ["I"]),
    ];

    private readonly Dictionary<string, string> _words = new(StringComparer.Ordinal);
    private readonly Regex? _pattern;

    /// <summary>The standard list with the church's own words; see the remarks of <see cref="WordList"/> for how these are written.</summary>
    /// <param name="own">The church's own words, one per line.</param>
    /// <param name="language">The language of the church ("nl", "en-GB", ...), for the words of that language only; null for none.</param>
    public WordList(string? own = null, string? language = null)
    {
        foreach (var word in StandardFor(language))
        {
            _words[Key(word)] = word;
        }

        foreach (var line in (own ?? string.Empty).Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.StartsWith('-'))
            {
                _words.Remove(Key(line[1..]));
                continue;
            }

            var parts = line.Split('=', 2, StringSplitOptions.TrimEntries);
            var right = Spaced(parts[^1]);
            if (right.Length > 0 && Key(parts[0]).Length > 0 && right.Any(char.IsLetterOrDigit))
            {
                _words[Key(parts[0])] = right;
            }
        }

        if (_words.Count > 0)
        {
            // Longest first, so "Heilige Geest" is found before a shorter word in it would be.
            var words = _words.Keys.OrderByDescending(k => k.Length).Select(k => Regex.Escape(k).Replace("\\ ", "[ \\t]+", StringComparison.Ordinal));
            // A word stands alone: not in a longer word (also not after an accent that is written apart, as in text
            // copied from a PDF), not as a syllable of a word split with hyphens ("heer-lijk-heid"), and not as the
            // start of a word with a chord in it ("u[D]ren").
            _pattern = new Regex(@"\{[^}\n]*\}|\[[^\]\n]*\]|(?<![\p{L}\p{N}\p{M}]|\p{L}-)(?<word>" + string.Join('|', words) + @")(?![\p{L}\p{N}\p{M}]|-\p{L}|\[[^\]\n]*\]\p{L})",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        }
    }

    /// <summary>
    /// The words of the standard list for a church with this language ("nl", "en-GB", ...), as they are written:
    /// the names of every language, and the short words of its own.
    /// </summary>
    public static IReadOnlyList<string> StandardFor(string? language)
    {
        var code = (language ?? string.Empty).Split('-', '_')[0].Trim();
        return [.. Names, .. OfOneLanguage.Where(l => l.Language.Equals(code, StringComparison.OrdinalIgnoreCase)).SelectMany(l => l.Words)];
    }

    /// <summary>The words of this list as they are written, in the order of the alphabet.</summary>
    public IReadOnlyList<string> Words => [.. _words.Values.Distinct(StringComparer.Ordinal).Order(StringComparer.CurrentCultureIgnoreCase)];

    /// <summary>
    /// The text with every word written as in the list, and what was corrected. Chord lines, chords in square
    /// brackets and anything in braces (formatting and comments) stay as they are; so does a word in capitals
    /// that only differs in its capitals ("HEER"), since that is written so on purpose.
    /// </summary>
    public (string Text, IReadOnlyList<WordFix> Fixes) Correct(string? text)
    {
        if (string.IsNullOrEmpty(text) || _pattern is null)
        {
            return (text ?? string.Empty, []);
        }

        var counts = new Dictionary<(string From, string To), int>();
        var result = new StringBuilder(text.Length);
        var start = 0;
        while (start <= text.Length)
        {
            var end = text.IndexOf('\n', start);
            var line = end < 0 ? text[start..] : text[start..end];
            try
            {
                result.Append(LineTypeChecker.IsChords(line.TrimEnd('\r')) ? line : _pattern.Replace(line, match => Right(match, counts)));
            }
            catch (RegexMatchTimeoutException)
            {
                // A line no song has (thousands of brackets): nothing is corrected rather than the editor stopping.
                return (text, []);
            }

            if (end < 0)
            {
                break;
            }

            result.Append('\n');
            start = end + 1;
        }

        return (result.ToString(), [.. counts.Select(c => new WordFix(c.Key.From, c.Key.To, c.Value)).OrderByDescending(f => f.Times).ThenBy(f => f.From, StringComparer.CurrentCultureIgnoreCase)]);
    }

    private string Right(Match match, Dictionary<(string From, string To), int> counts)
    {
        var found = match.Groups["word"];
        if (!found.Success || !_words.TryGetValue(Key(found.Value), out var right) || Spaced(found.Value) == right)
        {
            return match.Value;
        }

        var written = found.Value;
        var onlyCapitals = string.Equals(Spaced(written), right, StringComparison.OrdinalIgnoreCase);
        if (onlyCapitals && written.Count(char.IsLetter) > 1 && written.Where(char.IsLetter).All(char.IsUpper))
        {
            return match.Value;
        }

        if (right.Any(char.IsLetter) && !right.Any(char.IsUpper) && char.IsUpper(written[0]))
        {
            // A word that has no capitals of its own ("halleluja") keeps how it was written: at the start of a line
            // with a capital, in a line of capitals in capitals.
            right = written.Where(char.IsLetter).All(char.IsUpper) && written.Count(char.IsLetter) > 1
                ? right.ToUpperInvariant()
                : char.ToUpperInvariant(right[0]) + right[1..];
            if (Spaced(written) == right)
            {
                return match.Value;
            }
        }

        counts[(Spaced(written), right)] = counts.GetValueOrDefault((Spaced(written), right)) + 1;
        return right;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    private static string Spaced(string text) => Spaces().Replace(text.Trim(), " ");

    private static string Key(string text) => Spaced(text).ToLowerInvariant();
}
