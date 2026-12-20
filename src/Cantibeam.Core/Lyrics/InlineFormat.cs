using System.Text;
using Cantibeam.Core.Themes;

namespace Cantibeam.Core.Lyrics;

/// <summary>What a part of a line looks like besides the theme: bold, italic, underlined or another colour.</summary>
public sealed record FormatSpan(int Start, int Length, bool Bold, bool Italic, bool Underline, ThemeColor? Color);

/// <summary>
/// Formatting inside song and text lines: {b}bold{/b}, {i}italic{/i}, {u}underlined{/u} and
/// {color:red}coloured{/color} (a name or #RRGGBB). Tags may be nested and run on to the following lines until
/// they are closed. Anything else in braces, such as {clock}, stays as it is.
/// </summary>
public static class InlineFormat
{
    private static readonly Dictionary<string, ThemeColor> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["red"] = new(230, 40, 40),
        ["green"] = new(60, 190, 80),
        ["blue"] = new(60, 130, 240),
        ["yellow"] = new(255, 220, 40),
        ["orange"] = new(255, 150, 30),
        ["purple"] = new(170, 90, 220),
        ["pink"] = new(255, 120, 180),
        ["white"] = ThemeColor.White,
        ["black"] = ThemeColor.Black,
        ["gray"] = new(150, 150, 150),
        ["grey"] = new(150, 150, 150),
    };

    /// <summary>The text without the tags, the formatted parts, and for each place in the text its place without the tags.</summary>
    public static (string Plain, IReadOnlyList<FormatSpan> Spans, int[] Map) Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var plain = new StringBuilder(text.Length);
        var spans = new List<FormatSpan>();
        var map = new int[text.Length + 1];
        int bold = 0, italic = 0, underline = 0;
        var colors = new Stack<ThemeColor>();
        var runStart = 0;

        void Close()
        {
            if (plain.Length > runStart && (bold > 0 || italic > 0 || underline > 0 || colors.Count > 0))
            {
                spans.Add(new FormatSpan(runStart, plain.Length - runStart, bold > 0, italic > 0, underline > 0, colors.Count > 0 ? colors.Peek() : null));
            }

            runStart = plain.Length;
        }

        var i = 0;
        while (i < text.Length)
        {
            map[i] = plain.Length;
            if (text[i] == '{' && Tag(text, i) is { } tag)
            {
                Close();
                switch (tag.Name)
                {
                    case "b": bold++; break;
                    case "/b": bold = Math.Max(0, bold - 1); break;
                    case "i": italic++; break;
                    case "/i": italic = Math.Max(0, italic - 1); break;
                    case "u": underline++; break;
                    case "/u": underline = Math.Max(0, underline - 1); break;
                    case "color": colors.Push(tag.Color!.Value); break;
                    case "/color": colors.TryPop(out _); break;
                }

                for (var k = i; k < i + tag.Length; k++)
                {
                    map[k] = plain.Length;
                }

                i += tag.Length;
                continue;
            }

            plain.Append(text[i]);
            i++;
        }

        map[text.Length] = plain.Length;
        Close();
        return (plain.ToString(), spans, map);
    }

    /// <summary>The text without its formatting tags.</summary>
    public static string Strip(string text) => text.Contains('{', StringComparison.Ordinal) ? Parse(text).Plain : text;

    /// <summary>The colour names {color:...} knows.</summary>
    public static IReadOnlyCollection<string> ColorNames => Names.Keys;

    /// <summary>
    /// Puts <paramref name="open"/> and <paramref name="close"/> around the selected text (or at the caret when nothing is
    /// selected) and returns the new text with the selection, now inside the tags.
    /// </summary>
    public static (string Text, int SelectionStart, int SelectionEnd) Wrap(string? text, int start, int end, string open, string close)
    {
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(close);
        text ??= string.Empty;
        (start, end) = (Math.Clamp(Math.Min(start, end), 0, text.Length), Math.Clamp(Math.Max(start, end), 0, text.Length));
        var result = text[..start] + open + text[start..end] + close + text[end..];
        return (result, start + open.Length, end + open.Length);
    }

    /// <summary>Whether <paramref name="text"/> is one formatting tag, such as {b} or {color:red}.</summary>
    internal static bool IsTag(string text) => Tag(text, 0) is { } tag && tag.Length == text.Length;

    /// <summary>Whether a text has formatting tags.</summary>
    public static bool HasTags(string text) => text.Contains('{', StringComparison.Ordinal) && Parse(text).Plain.Length != text.Length;

    private static (string Name, int Length, ThemeColor? Color)? Tag(string text, int at)
    {
        var end = text.IndexOf('}', at);
        if (end < 0 || end - at > 24)
        {
            return null;
        }

        var inner = text[(at + 1)..end].Trim().ToLowerInvariant();
        var length = end - at + 1;
        if (inner is "b" or "/b" or "i" or "/i" or "u" or "/u" or "/color")
        {
            return (inner, length, null);
        }

        if (inner.StartsWith("color:", StringComparison.Ordinal))
        {
            var value = inner[6..].Trim();
            if (Names.TryGetValue(value, out var named))
            {
                return ("color", length, named);
            }

            if (value.StartsWith('#') && value.Length is 4 or 7 && ThemeColor.TryParse(value, out var color))
            {
                return ("color", length, color);
            }
        }

        return null;
    }
}
