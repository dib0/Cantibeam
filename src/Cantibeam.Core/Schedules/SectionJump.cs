using System.Text.RegularExpressions;
using Cantibeam.Core.Lyrics;

namespace Cantibeam.Core.Schedules;

/// <summary>
/// Finds the slide to jump to when the operator types a section key such as V1, C or B during a song: the
/// same keys as a song's sequence. A section split over several slides is entered at its first slide.
/// </summary>
public static partial class SectionJump
{
    [GeneratedRegex(@"\s*\((\d+)/\d+\)$")]
    private static partial Regex PartSuffix();

    /// <summary>The sequence key of a slide's section, such as "V1" for "Verse 1 (2/3)"; empty when it has none.</summary>
    public static string KeyOf(Slide slide)
    {
        ArgumentNullException.ThrowIfNull(slide);
        return LyricsParser.SequenceKey(PartSuffix().Replace(slide.Label, string.Empty));
    }

    /// <summary>The section keys of the slides, each once, in the order they first come.</summary>
    public static IReadOnlyList<string> Keys(IReadOnlyList<Slide> slides)
    {
        ArgumentNullException.ThrowIfNull(slides);
        return [.. slides.Select(KeyOf).Where(k => k.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// The slide where the section <paramref name="typed"/> starts next after <paramref name="current"/>, going round
    /// to the first one; null when the song has no such section. A key matches exactly, or a letter key matches
    /// the numbered sections it starts (V finds V1, V2, and so on), so pressing it again goes to the next one.
    /// </summary>
    public static int? Find(IReadOnlyList<Slide> slides, string typed, int current)
    {
        ArgumentNullException.ThrowIfNull(slides);
        typed = (typed ?? string.Empty).Trim();
        if (typed.Length == 0)
        {
            return null;
        }

        var keys = slides.Select(KeyOf).ToArray();
        var starts = Enumerable.Range(0, slides.Count).Where(i => keys[i].Length > 0 && IsStart(slides, keys, i)).ToArray();
        var matches = starts.Where(i => string.Equals(keys[i], typed, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length == 0 && typed.All(char.IsLetter))
        {
            matches = [.. starts.Where(i => keys[i].StartsWith(typed, StringComparison.OrdinalIgnoreCase) && keys[i][typed.Length..].All(char.IsDigit))];
        }

        if (matches.Length == 0)
        {
            return null;
        }

        return matches.FirstOrDefault(i => i > current, matches[0]);
    }

    // The first slide of a section: the song's first slide, another section than the one before, or part 1 of a split one.
    private static bool IsStart(IReadOnlyList<Slide> slides, string[] keys, int i)
    {
        if (i == 0 || !string.Equals(keys[i], keys[i - 1], StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var part = PartSuffix().Match(slides[i].Label);
        return !part.Success || part.Groups[1].Value == "1";
    }
}
