using System.Globalization;
using Cantibeam.Core.Lyrics;

namespace Cantibeam.Core.Schedules;

/// <summary>The slides of a presentation to show, as people write them: "1-3, 5". The order counts: "5, 1-3" starts with slide 5.</summary>
public static class SlideSelection
{
    /// <summary>The highest slide number that can be chosen.</summary>
    public const int MaxSlide = 2000;

    /// <summary>The slide numbers in <paramref name="text"/>, each once; null when it is empty or not a list of numbers and ranges.</summary>
    public static IReadOnlyList<int>? Parse(string? text) => VerseSelection.Parse(text, MaxSlide);

    /// <summary>"1-3, 5" from slide numbers, in their order.</summary>
    public static string Format(IReadOnlyList<int> slides)
    {
        ArgumentNullException.ThrowIfNull(slides);
        var parts = new List<string>();
        for (var i = 0; i < slides.Count;)
        {
            var end = i;
            while (end + 1 < slides.Count && slides[end + 1] == slides[end] + 1)
            {
                end++;
            }

            parts.Add(end - i < 2
                ? string.Join(", ", slides.Skip(i).Take(end - i + 1))
                : string.Create(CultureInfo.InvariantCulture, $"{slides[i]}-{slides[end]}"));
            i = end + 1;
        }

        return string.Join(", ", parts);
    }
}
