using System.Globalization;
using System.Text;

namespace Cantibeam.Core.Themes;

/// <summary>
/// Reads and writes Quelea's theme string ("key:value$key:value"), used in .th files,
/// schedule files and the song database.
/// </summary>
public static class QueleaThemeFormat
{
    public static Theme Parse(string? text, Func<string, string>? resolvePath = null)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Theme.Default;
        }

        var theme = Theme.Default;
        var shadow = new TextShadow();
        var background = (Kind: BackgroundKind.Color, Path: (string?)null);
        foreach (var part in text.Trim().Split('$'))
        {
            var colon = part.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
            {
                continue;
            }

            var key = part[..colon].Trim().ToLowerInvariant();
            var value = part[(colon + 1)..].Trim();
            switch (key)
            {
                case "fontname": theme = theme with { FontFamily = value }; break;
                case "translatefontname": theme = theme with { TranslateFontFamily = value }; break;
                case "fontcolour": theme = theme with { FontColor = ThemeColor.Parse(value, theme.FontColor) }; break;
                case "translatefontcolour": theme = theme with { TranslateFontColor = ThemeColor.Parse(value, theme.TranslateFontColor) }; break;
                case "isfontbold" or "fontbold": theme = theme with { Bold = ParseBool(value) }; break;
                case "isfontitalic" or "fontitalic": theme = theme with { Italic = ParseBool(value) }; break;
                case "istranslatefontbold": theme = theme with { TranslateBold = ParseBool(value) }; break;
                case "istranslatefontitalic": theme = theme with { TranslateItalic = ParseBool(value) }; break;
                case "backgroundcolour": theme = theme with { BackgroundColor = ThemeColor.Parse(value, theme.BackgroundColor) }; break;
                case "backgroundimage":
                    if (value.Length > 0)
                    {
                        background = (BackgroundKind.Image, resolvePath?.Invoke(value) ?? value);
                    }

                    break;
                case "backgroundvideo":
                    if (value.Length > 0)
                    {
                        background = (BackgroundKind.Video, resolvePath?.Invoke(value) ?? value);
                    }

                    break;
                case "backgroundcamera": background = (BackgroundKind.Camera, value); break;
                case "vidstretch": theme = theme with { StretchVideo = ParseBool(value) }; break;
                case "themename": theme = theme with { Name = value }; break;
                case "themename64":
                    try
                    {
                        theme = theme with { Name = Encoding.UTF8.GetString(Convert.FromBase64String(value)) };
                    }
                    catch (FormatException)
                    {
                        // Keep the previous name when the encoded one is damaged.
                    }

                    break;
                case "shadowcolor": shadow = shadow with { Color = ThemeColor.Parse(value, shadow.Color) }; break;
                case "shadowx": shadow = shadow with { OffsetX = ParseDouble(value, shadow.OffsetX) }; break;
                case "shadowy": shadow = shadow with { OffsetY = ParseDouble(value, shadow.OffsetY) }; break;
                case "shadowradius": shadow = shadow with { Radius = ParseDouble(value, shadow.Radius) }; break;
                case "shadowuse": shadow = shadow with { Enabled = ParseBool(value) }; break;
                case "textposition": theme = theme with { Position = ParseEnum(value, TextPosition.Default) }; break;
                case "textalignment": theme = theme with { Alignment = ParseEnum(value, TextAlign.Center) }; break;
                case "uppercase": theme = theme with { Uppercase = ParseBool(value) }; break;
                case "margin": theme = theme with { MarginPercent = Math.Clamp(ParseDouble(value, 0), 0, 30) }; break;
                case "fade": theme = theme with { FadeMilliseconds = (int)Math.Clamp(ParseDouble(value, 0), 0, Theme.MaxFadeMilliseconds) }; break;
            }
        }

        return theme with { Shadow = shadow, BackgroundKind = background.Kind, BackgroundPath = background.Path };
    }

    public static string Format(Theme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        var sb = new StringBuilder();
        sb.Append("fontname:").Append(theme.FontFamily)
          .Append("$translatefontname:").Append(theme.TranslateFontFamily)
          .Append("$fontcolour:").Append(theme.FontColor.ToQueleaString())
          .Append("$translatefontcolour:").Append(theme.TranslateFontColor.ToQueleaString());
        if (theme.Name.Contains('$', StringComparison.Ordinal) || theme.Name.Contains(':', StringComparison.Ordinal))
        {
            sb.Append("$themename64:").Append(Convert.ToBase64String(Encoding.UTF8.GetBytes(theme.Name)));
        }
        else
        {
            sb.Append("$themename:").Append(theme.Name);
        }

        sb.Append("$isFontBold:").Append(Bool(theme.Bold))
          .Append("$isFontItalic:").Append(Bool(theme.Italic))
          .Append("$isTranslateFontBold:").Append(Bool(theme.TranslateBold))
          .Append("$isTranslateFontItalic:").Append(Bool(theme.TranslateItalic));
        switch (theme.BackgroundKind)
        {
            case BackgroundKind.Image:
                sb.Append("$backgroundimage:").Append(theme.BackgroundPath);
                break;
            case BackgroundKind.Video:
                sb.Append("$backgroundvideo:").Append(theme.BackgroundPath)
                  .Append("$vidstretch:").Append(Bool(theme.StretchVideo));
                break;
            case BackgroundKind.Camera:
                // Quelea has no camera backgrounds; it shows the colour and ignores the camera key.
                sb.Append("$backgroundcolour:").Append(theme.BackgroundColor.ToQueleaString())
                  .Append("$backgroundcamera:").Append(theme.BackgroundPath)
                  .Append("$vidstretch:").Append(Bool(theme.StretchVideo));
                break;
            default:
                sb.Append("$backgroundcolour:").Append(theme.BackgroundColor.ToQueleaString());
                break;
        }

        sb.Append("$shadowcolor:").Append(theme.Shadow.Color.ToQueleaString())
          .Append("$shadowX:").Append(theme.Shadow.OffsetX.ToString(CultureInfo.InvariantCulture))
          .Append("$shadowY:").Append(theme.Shadow.OffsetY.ToString(CultureInfo.InvariantCulture))
          .Append("$shadowradius:").Append(theme.Shadow.Radius.ToString(CultureInfo.InvariantCulture))
          .Append("$shadowuse:").Append(Bool(theme.Shadow.Enabled))
          .Append("$textposition:").Append((int)theme.Position)
          .Append("$textalignment:").Append((int)theme.Alignment);

        // Cantibeam additions; only written when used, so plain themes stay identical to Quelea's files.
        // Quelea ignores keys it does not know.
        if (theme.Uppercase)
        {
            sb.Append("$uppercase:true");
        }

        if (theme.MarginPercent > 0)
        {
            sb.Append("$margin:").Append(theme.MarginPercent.ToString(CultureInfo.InvariantCulture));
        }

        if (theme.FadeMilliseconds is { } fade)
        {
            sb.Append("$fade:").Append(Math.Clamp(fade, 0, Theme.MaxFadeMilliseconds).ToString(CultureInfo.InvariantCulture));
        }

        return sb.ToString();
    }

    private static string Bool(bool b) => b ? "true" : "false";

    private static bool ParseBool(string value) => bool.TryParse(value, out var b) && b;

    private static double ParseDouble(string value, double fallback) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : fallback;

    private static T ParseEnum<T>(string value, T fallback)
        where T : struct, Enum =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i)
        && Enum.IsDefined((T)Enum.ToObject(typeof(T), i))
            ? (T)Enum.ToObject(typeof(T), i)
            : fallback;
}
