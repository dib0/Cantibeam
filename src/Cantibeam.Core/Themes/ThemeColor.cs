using System.Globalization;
using System.Text.RegularExpressions;

namespace Cantibeam.Core.Themes;

/// <summary>An sRGB colour with alpha. Parses Quelea's JavaFX and java.awt colour strings.</summary>
public readonly partial record struct ThemeColor(byte R, byte G, byte B, byte A = 255)
{
    public static readonly ThemeColor White = new(255, 255, 255);
    public static readonly ThemeColor Black = new(0, 0, 0);

    [GeneratedRegex(@"r=(\d+),g=(\d+),b=(\d+)")]
    private static partial Regex AwtColor();

    /// <summary>Formats as #RRGGBBAA.</summary>
    public override string ToString() => $"#{R:X2}{G:X2}{B:X2}{A:X2}";

    /// <summary>Formats as Quelea/JavaFX 0xRRGGBBAA, for export.</summary>
    public string ToQueleaString() => $"0x{R:x2}{G:x2}{B:x2}{A:x2}";

    public static ThemeColor Parse(string? value, ThemeColor fallback)
        => TryParse(value, out var color) ? color : fallback;

    /// <summary>
    /// Accepts #RGB, #RRGGBB, #RRGGBBAA, 0xRRGGBBAA (JavaFX) and java.awt.Color[r=..,g=..,b=..].
    /// </summary>
    public static bool TryParse(string? value, out ThemeColor color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var s = value.Trim();
        var awt = AwtColor().Match(s);
        if (awt.Success)
        {
            color = new ThemeColor(ClampByte(awt.Groups[1].Value), ClampByte(awt.Groups[2].Value), ClampByte(awt.Groups[3].Value));
            return true;
        }

        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            s = s[2..];
        }
        else if (s.StartsWith('#'))
        {
            s = s[1..];
        }

        if (s.Length == 3)
        {
            s = string.Concat(s[0], s[0], s[1], s[1], s[2], s[2]);
        }

        if ((s.Length != 6 && s.Length != 8) || !uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v))
        {
            return false;
        }

        color = s.Length == 6
            ? new ThemeColor((byte)(v >> 16), (byte)(v >> 8), (byte)v)
            : new ThemeColor((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }

    private static byte ClampByte(string s) =>
        int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? (byte)Math.Clamp(v, 0, 255) : (byte)0;
}
