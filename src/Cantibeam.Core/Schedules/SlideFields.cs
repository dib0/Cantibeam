namespace Cantibeam.Core.Schedules;

/// <summary>
/// Placeholders in slide text that show a live time: {clock} the time of day, {item} how long the live item
/// has been on screen, {service} how long the service has been going and {stopwatch} the operator's
/// stopwatch. Other text in braces is left alone.
/// </summary>
public static class SlideFields
{
    /// <summary>Gives the value of a placeholder, or null for one it does not know.</summary>
    public interface ISource
    {
        string? FieldValue(string field);
    }

    public const string Clock = "{clock}";
    public const string Item = "{item}";
    public const string Service = "{service}";
    public const string Stopwatch = "{stopwatch}";

    public static IReadOnlyList<string> All { get; } = [Clock, Item, Service, Stopwatch];

    /// <summary>Whether a line holds a placeholder.</summary>
    public static bool HasField(string? line) =>
        line is not null && line.Contains('{', StringComparison.Ordinal) && All.Any(f => line.Contains(f, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether any line of the slide (lyrics, translation or footer) holds a placeholder.</summary>
    public static bool HasFields(Slide? slide) =>
        slide is not null && (slide.Lines.Any(HasField) || slide.TranslationLines.Any(HasField) || slide.FooterLines.Any(HasField));

    /// <summary>The line with each placeholder replaced by its value; a field without a value stays as it is.</summary>
    public static string Expand(string line, Func<string, string?> value)
    {
        if (!HasField(line))
        {
            return line;
        }

        foreach (var field in All)
        {
            if (line.Contains(field, StringComparison.OrdinalIgnoreCase) && value(field) is { } text)
            {
                line = line.Replace(field, text, StringComparison.OrdinalIgnoreCase);
            }
        }

        return line;
    }

    /// <summary>The slide with all placeholders filled in; the same slide when it has none.</summary>
    public static Slide Expand(Slide slide, Func<string, string?> value) =>
        !HasFields(slide)
            ? slide
            : slide with
            {
                Lines = [.. slide.Lines.Select(l => Expand(l, value))],
                TranslationLines = [.. slide.TranslationLines.Select(l => Expand(l, value))],
                FooterLines = [.. slide.FooterLines.Select(l => Expand(l, value))],
            };
}
