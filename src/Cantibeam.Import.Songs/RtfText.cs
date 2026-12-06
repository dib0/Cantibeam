using System.Globalization;
using System.Text;

namespace Cantibeam.Import.Songs;

/// <summary>
/// Extracts plain text from RTF, as stored by EasyWorship and ProPresenter: paragraphs become lines,
/// \uN and \'hh escapes are decoded, and font tables, pictures and other destinations are skipped.
/// </summary>
public static class RtfText
{
    private static readonly HashSet<string> SkippedDestinations = new(StringComparer.Ordinal)
    {
        "fonttbl", "colortbl", "stylesheet", "info", "pict", "header", "footer", "headerl", "headerr", "footerl",
        "footerr", "object", "listtable", "listoverridetable", "rsidtbl", "generator", "themedata", "colorschememapping",
        "latentstyles", "datastore", "xmlnstbl", "fldinst", "filetbl", "revtbl",
    };

    public static string ToPlainText(string rtf)
    {
        ArgumentNullException.ThrowIfNull(rtf);
        if (!rtf.TrimStart().StartsWith("{\\rtf", StringComparison.Ordinal))
        {
            return rtf;
        }

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var text = new StringBuilder(rtf.Length / 2);
        var stack = new Stack<(bool Skip, int UnicodeSkip)>();
        var skip = false;
        var unicodeSkip = 1;
        var pendingSkip = 0;
        var encoding = Encoding.GetEncoding(1252);
        var bytes = new List<byte>();

        void FlushBytes()
        {
            if (bytes.Count > 0)
            {
                if (!skip)
                {
                    text.Append(encoding.GetString([.. bytes]));
                }

                bytes.Clear();
            }
        }

        var i = 0;
        while (i < rtf.Length)
        {
            var c = rtf[i];
            if (c != '\\' || i + 1 >= rtf.Length || rtf[i + 1] != '\'')
            {
                FlushBytes();
            }

            switch (c)
            {
                case '{':
                    stack.Push((skip, unicodeSkip));
                    i++;
                    break;
                case '}':
                    (skip, unicodeSkip) = stack.Count > 0 ? stack.Pop() : (false, 1);
                    i++;
                    break;
                case '\r' or '\n':
                    i++;
                    break;
                case '\\':
                    i++;
                    if (i >= rtf.Length)
                    {
                        break;
                    }

                    var symbol = rtf[i];
                    if (symbol == '\'')
                    {
                        // \'hh: one byte in the document's code page.
                        if (i + 2 < rtf.Length && byte.TryParse(rtf.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
                        {
                            if (pendingSkip > 0)
                            {
                                pendingSkip--;
                            }
                            else
                            {
                                bytes.Add(b);
                            }
                        }

                        i += 3;
                        break;
                    }

                    if (!char.IsAsciiLetter(symbol))
                    {
                        // Control symbols: \* marks an optional destination, \~ is a non-breaking space,
                        // \_ a non-breaking hyphen, \- an optional hyphen; \\, \{ and \} are literal.
                        i++;
                        if (symbol == '*')
                        {
                            skip = true;
                        }
                        else if (!skip && symbol != '-')
                        {
                            text.Append(symbol switch { '~' => (char)0xA0, '_' => '-', _ => symbol });
                        }

                        break;
                    }

                    var start = i;
                    while (i < rtf.Length && char.IsAsciiLetter(rtf[i]))
                    {
                        i++;
                    }

                    var word = rtf[start..i];
                    int? parameter = null;
                    var paramStart = i;
                    if (i < rtf.Length && (rtf[i] == '-' || char.IsAsciiDigit(rtf[i])))
                    {
                        i++;
                        while (i < rtf.Length && char.IsAsciiDigit(rtf[i]))
                        {
                            i++;
                        }

                        if (int.TryParse(rtf.AsSpan(paramStart, i - paramStart), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var p))
                        {
                            parameter = p;
                        }
                    }

                    if (i < rtf.Length && rtf[i] == ' ')
                    {
                        i++;
                    }

                    switch (word)
                    {
                        case "par" or "line" or "sect" or "page":
                            if (!skip)
                            {
                                text.Append('\n');
                            }

                            break;
                        case "tab":
                            if (!skip)
                            {
                                text.Append('\t');
                            }

                            break;
                        case "u" when parameter is { } code:
                            if (!skip)
                            {
                                text.Append((char)(code < 0 ? code + 65536 : code));
                            }

                            pendingSkip = unicodeSkip;
                            break;
                        case "uc" when parameter is { } count:
                            unicodeSkip = Math.Clamp(count, 0, 4);
                            break;
                        case "ansicpg" when parameter is { } page:
                            try
                            {
                                encoding = Encoding.GetEncoding(page);
                            }
                            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
                            {
                                // Keep Windows-1252.
                            }

                            break;
                        default:
                            if (SkippedDestinations.Contains(word))
                            {
                                skip = true;
                            }

                            break;
                    }

                    continue;
                default:
                    if (pendingSkip > 0)
                    {
                        pendingSkip--;
                    }
                    else if (!skip)
                    {
                        text.Append(c);
                    }

                    i++;
                    break;
            }
        }

        FlushBytes();
        return text.ToString().Replace("\r", string.Empty, StringComparison.Ordinal);
    }
}
