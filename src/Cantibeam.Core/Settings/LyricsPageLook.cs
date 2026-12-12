using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Cantibeam.Core.Settings;

/// <summary>
/// The lyrics page's default font, text size and colours, as a small style sheet the page loads. Everything
/// that goes into it is checked first (colours must be #RRGGBB, font names only hold letters, digits, spaces
/// and hyphens), so a setting can never add other CSS to the page.
/// </summary>
public static class LyricsPageLook
{
    public const string DefaultTextColor = "#EEF1F5";

    public const string DefaultBackgroundColor = "#101318";

    public const int MinTextSize = 50;

    public const int MaxTextSize = 300;

    /// <summary>Fonts most phones, tablets and computers have, or the browser maps to one they have.</summary>
    public static IReadOnlyList<string> SuggestedFonts { get; } =
    [
        "Arial", "Helvetica", "Verdana", "Tahoma", "Trebuchet MS", "Segoe UI", "Roboto", "Open Sans",
        "Georgia", "Times New Roman", "Garamond", "Palatino", "Courier New",
        "sans-serif", "serif", "monospace",
    ];

    /// <summary>The colour as #RRGGBB in capitals, or null when it is not a colour written that way (#RGB is widened).</summary>
    public static string? NormaliseColor(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text) || text[0] != '#' || text.Skip(1).Any(c => !char.IsAsciiHexDigit(c)))
        {
            return null;
        }

        return text.Length switch
        {
            7 => text.ToUpperInvariant(),
            4 => string.Concat("#", text[1], text[1], text[2], text[2], text[3], text[3]).ToUpperInvariant(),
            _ => null,
        };
    }

    /// <summary>The font name with anything but letters, digits, spaces and hyphens taken out; null when nothing is left.</summary>
    public static string? NormaliseFont(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var kept = new string([.. value.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-')]).Trim();
        while (kept.Contains("  ", StringComparison.Ordinal))
        {
            kept = kept.Replace("  ", " ", StringComparison.Ordinal);
        }

        return kept.Length == 0 ? null : kept[..Math.Min(kept.Length, 64)];
    }

    /// <summary>Whether a colour is light, so the page's own controls (check box, scroll bar) are drawn dark on it.</summary>
    public static bool IsLight(string color)
    {
        var c = NormaliseColor(color) ?? DefaultBackgroundColor;
        var r = int.Parse(c.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var g = int.Parse(c.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var b = int.Parse(c.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return 0.299 * r + 0.587 * g + 0.114 * b > 150;
    }

    /// <summary>The style sheet for the lyrics page with these settings.</summary>
    public static string Css(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var text = NormaliseColor(settings.LyricsPageTextColor) ?? DefaultTextColor;
        var background = NormaliseColor(settings.LyricsPageBackgroundColor) ?? DefaultBackgroundColor;
        var size = Math.Clamp(settings.LyricsPageTextSize, MinTextSize, MaxTextSize) / 100.0;
        var font = NormaliseFont(settings.LyricsPageFont);
        var family = font is null
            ? "system-ui, -apple-system, \"Segoe UI\", Roboto, sans-serif"
            : Generic(font) ?? $"\"{font}\", system-ui, -apple-system, \"Segoe UI\", Roboto, sans-serif";

        var css = new StringBuilder();
        css.Append(":root { color-scheme: ").Append(IsLight(background) ? "light" : "dark").Append("; ");
        css.Append("--lyrics-bg: ").Append(background).Append("; ");
        css.Append("--lyrics-text: ").Append(text).Append("; ");
        css.Append("--lyrics-font: ").Append(family).Append("; ");
        css.Append("--lyrics-size: ").Append(size.ToString("0.##", CultureInfo.InvariantCulture)).Append("; }\n");
        return css.ToString();
    }

    /// <summary>The longest default text the lyrics page shows while nothing is live.</summary>
    public const int MaxIdleTextLength = 1000;

    /// <summary>
    /// What the lyrics page shows besides the slide, as JSON for the page: whether the title and the Chords check box
    /// are shown, and the text shown while nothing is live. The page puts the text in as text, never as HTML.
    /// </summary>
    public static string PageJson(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var idle = settings.LyricsPageIdleText?.Replace("\r\n", "\n", StringComparison.Ordinal).Trim() ?? string.Empty;
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteBoolean("title", settings.LyricsPageShowTitle);
            json.WriteBoolean("chords", settings.LyricsPageShowChords);
            json.WriteString("idle", idle[..Math.Min(idle.Length, MaxIdleTextLength)]);
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    // The browser's own font kinds are written without quotes, or they would be looked for as a font named so.
    private static string? Generic(string font) => font.ToLowerInvariant() switch
    {
        "sans-serif" or "serif" or "monospace" or "cursive" or "system-ui" => font.ToLowerInvariant(),
        _ => null,
    };
}
