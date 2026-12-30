using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Cantibeam.Core.Schedules.Booklets;

/// <summary>
/// Writes a <see cref="Booklet"/> as a PDF file on A4, with the fonts every PDF reader has (Helvetica and Courier),
/// so nothing needs to be installed or sent along. Those fonts hold the letters of Western European languages; a
/// letter outside them loses its accent or becomes a question mark (the Word file keeps every letter).
/// </summary>
public static class BookletPdf
{
    private const double Width = 595.28;
    private const double Height = 841.89;
    private const double Margin = 56.7; // 2 cm
    private const double Bottom = 62;

    // Widths of Helvetica for the characters 32 to 126, in thousandths of the font size.
    private static readonly int[] Helvetica =
    [
        278, 278, 355, 556, 556, 889, 667, 191, 333, 333, 389, 584, 278, 333, 278, 278,
        556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 278, 278, 584, 584, 584, 556,
        1015, 667, 667, 722, 722, 667, 611, 778, 722, 278, 500, 667, 556, 833, 722, 778,
        667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 278, 278, 278, 469, 556,
        333, 556, 556, 500, 556, 556, 278, 556, 556, 222, 222, 500, 222, 833, 556, 556,
        556, 556, 333, 500, 278, 556, 500, 722, 500, 500, 500, 334, 260, 334, 584,
    ];

    // The characters Windows-1252 holds between 128 and 159.
    private const string Extra = "€\0‚ƒ„…†‡ˆ‰Š‹Œ\0Ž\0\0‘’“”•–—˜™š›œ\0žŸ";

    private sealed record Look(int Font, double Size, double Leading, double Before);

    /// <summary>Writes the booklet to <paramref name="output"/>.</summary>
    public static void Write(Stream output, Booklet booklet)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(booklet);
        var pages = new List<StringBuilder>();
        foreach (var page in booklet.Pages)
        {
            Lay(page, booklet.WithChords, pages);
        }

        if (pages.Count == 0)
        {
            pages.Add(new StringBuilder());
        }

        for (var i = 0; i < pages.Count; i++)
        {
            // The service and the page number at the foot of every page.
            var foot = Fit(string.Create(CultureInfo.InvariantCulture, $"{booklet.Title} · {i + 1}/{pages.Count}"), 1, 8, Width - (2 * Margin));
            Show(pages[i], foot, 1, 8, (Width - Measure(foot, 1, 8)) / 2, 34);
        }

        using var file = new MemoryStream();
        var offsets = new List<long>();
        void Object(string body, byte[]? stream = null)
        {
            offsets.Add(file.Position);
            Ascii(file, string.Create(CultureInfo.InvariantCulture, $"{offsets.Count} 0 obj\n{body}\n"));
            if (stream is not null)
            {
                Ascii(file, "stream\n");
                file.Write(stream);
                Ascii(file, "\nendstream\n");
            }

            Ascii(file, "endobj\n");
        }

        Ascii(file, "%PDF-1.4\n%\u00e2\u00e3\u00cf\u00d3\n");
        const int First = 8; // 1 catalog, 2 pages, 3 to 6 fonts, 7 information; then a page and its content, in turns.
        Object("<< /Type /Catalog /Pages 2 0 R >>");
        Object(string.Create(CultureInfo.InvariantCulture,
            $"<< /Type /Pages /Count {pages.Count} /Kids [{string.Join(' ', Enumerable.Range(0, pages.Count).Select(i => string.Create(CultureInfo.InvariantCulture, $"{First + (2 * i)} 0 R")))}] >>"));
        foreach (var font in new[] { "Helvetica", "Helvetica-Bold", "Courier", "Courier-Bold" })
        {
            Object($"<< /Type /Font /Subtype /Type1 /BaseFont /{font} /Encoding /WinAnsiEncoding >>");
        }

        Object($"<< /Title <FEFF{Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(booklet.Title))}> /Producer (Cantibeam) >>");
        for (var i = 0; i < pages.Count; i++)
        {
            Object(string.Create(CultureInfo.InvariantCulture,
                $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {Width:0.##} {Height:0.##}] /Resources << /Font << /F1 3 0 R /F2 4 0 R /F3 5 0 R /F4 6 0 R >> >> /Contents {First + (2 * i) + 1} 0 R >>"));
            using var packed = new MemoryStream();
            using (var zip = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true))
            {
                zip.Write(Encoding.ASCII.GetBytes(pages[i].ToString()));
            }

            Object(string.Create(CultureInfo.InvariantCulture, $"<< /Length {packed.Length} /Filter /FlateDecode >>"), packed.ToArray());
        }

        var start = file.Position;
        Ascii(file, string.Create(CultureInfo.InvariantCulture, $"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n"));
        foreach (var offset in offsets)
        {
            Ascii(file, string.Create(CultureInfo.InvariantCulture, $"{offset:0000000000} 00000 n \n"));
        }

        Ascii(file, string.Create(CultureInfo.InvariantCulture, $"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R /Info 7 0 R >>\nstartxref\n{start}\n%%EOF\n"));
        file.Position = 0;
        file.CopyTo(output);
    }

    // Puts the groups of one page of the booklet on as many sheets as they need; a group that does not fit on what is
    // left of a sheet starts the next one.
    private static void Lay(BookletPage page, bool mono, List<StringBuilder> sheets)
    {
        var sheet = new StringBuilder();
        sheets.Add(sheet);
        var y = Height - Margin;
        var room = Width - (2 * Margin);
        foreach (var group in page.Groups)
        {
            var rows = new List<(string Text, Look Look)>();
            for (var i = 0; i < group.Count; i++)
            {
                var look = LookOf(group[i].Style, mono, first: i == 0);
                // A chord line and the lyrics under it are cut at the same place, so they stay in step.
                if (group[i].Style == BookletStyle.Chord && i + 1 < group.Count && group[i + 1].Style == BookletStyle.Text)
                {
                    var words = LookOf(BookletStyle.Text, mono, first: false);
                    var most = Math.Max(10, (int)(room / (words.Size * 0.6)));
                    var (chords, lyrics) = (group[i].Text, group[i + 1].Text);
                    while (Math.Max(chords.Length, lyrics.Length) > most)
                    {
                        var cut = lyrics.Length > most ? lyrics.LastIndexOf(' ', most - 1) : -1;
                        cut = cut < most / 2 ? most : cut + 1;
                        var above = chords.Length > cut ? chords[..cut] : chords;
                        if (!string.IsNullOrWhiteSpace(above))
                        {
                            rows.Add((above, look));
                        }

                        rows.Add((lyrics.Length > cut ? lyrics[..cut] : lyrics, words));
                        (chords, lyrics) = (chords.Length > cut ? chords[cut..] : string.Empty, lyrics.Length > cut ? lyrics[cut..] : string.Empty);
                        look = look with { Before = 0 };
                    }

                    if (!string.IsNullOrWhiteSpace(chords))
                    {
                        rows.Add((chords, look));
                    }

                    rows.Add((lyrics, words));
                    i++;
                    continue;
                }

                var wrapped = Wrap(group[i].Text, look.Font, look.Size, room);
                rows.AddRange(wrapped.Select((t, n) => (t, n == 0 ? look : look with { Before = 0 })));
            }

            var height = rows.Sum(r => r.Look.Leading + r.Look.Before);
            if (y - height < Bottom && y < Height - Margin && height <= Height - Margin - Bottom)
            {
                sheet = new StringBuilder();
                sheets.Add(sheet);
                y = Height - Margin;
            }

            for (var r = 0; r < rows.Count; r++)
            {
                var (text, look) = rows[r];
                // A chord line goes to the next sheet together with its lyrics.
                var needed = look.Leading + (r + 1 < rows.Count && look.Font == 4 ? rows[r + 1].Look.Leading : 0);
                if (y - needed - look.Before < Bottom && y < Height - Margin)
                {
                    sheet = new StringBuilder();
                    sheets.Add(sheet);
                    y = Height - Margin;
                }

                y -= (y < Height - Margin ? look.Before : 0) + look.Leading;
                Show(sheet, text, look.Font, look.Size, Margin, y);
            }

            // The items of the order of service follow each other closely.
            y -= group.All(l => l.Style == BookletStyle.Item) ? 1 : 10;
        }
    }

    private static Look LookOf(BookletStyle style, bool mono, bool first) => style switch
    {
        BookletStyle.Title => new Look(2, 20, 26, 0),
        BookletStyle.Subtitle => new Look(1, 10, 15, 0),
        BookletStyle.Heading => new Look(2, 11, 16, first ? 6 : 10),
        BookletStyle.Chord => new Look(4, 10.5, 12.5, 3),
        BookletStyle.Item => new Look(1, 12, 17, 0),
        _ => mono ? new Look(3, 10.5, 13.5, 0) : new Look(1, 12, 17, 0),
    };

    private static void Show(StringBuilder sheet, string text, int font, double size, double x, double y)
    {
        if (text.Length == 0)
        {
            return;
        }

        sheet.Append(CultureInfo.InvariantCulture, $"BT /F{font} {size:0.##} Tf {x:0.##} {y:0.##} Td <{Convert.ToHexString(Encode(text))}> Tj ET\n");
    }

    private static IEnumerable<string> Wrap(string text, int font, double size, double room)
    {
        if (Measure(text, font, size) <= room)
        {
            yield return text;
            yield break;
        }

        var line = new StringBuilder();
        foreach (var word in text.Split(' '))
        {
            var piece = word;
            if (line.Length > 0 && Measure(line + " " + piece, font, size) > room)
            {
                yield return line.ToString();
                line.Clear();
            }

            // A word wider than the page is cut.
            while (Measure(piece, font, size) > room)
            {
                var fits = Fit(piece, font, size, room, dots: false);
                yield return fits;
                piece = piece[fits.Length..];
            }

            line.Append(line.Length > 0 ? " " : null).Append(piece);
        }

        if (line.Length > 0)
        {
            yield return line.ToString();
        }
    }

    private static string Fit(string text, int font, double size, double room, bool dots = true)
    {
        if (Measure(text, font, size) <= room)
        {
            return text;
        }

        var length = text.Length;
        while (length > 1 && Measure(text[..length] + (dots ? "..." : null), font, size) > room)
        {
            length--;
        }

        return text[..length] + (dots ? "..." : null);
    }

    private static double Measure(string text, int font, double size)
    {
        if (font >= 3)
        {
            return text.Length * 0.6 * size;
        }

        var total = 0;
        foreach (var b in Encode(text))
        {
            total += b is >= 32 and <= 126 ? Helvetica[b - 32] : Helvetica[Base(b) - 32];
        }

        // The bold letters are a little wider.
        return total * size / 1000 * (font == 2 ? 1.07 : 1);
    }

    // The letter without its accent, for its width: é is as wide as e.
    private static int Base(byte code)
    {
        var letter = Encoding.Latin1.GetString([code]).Normalize(NormalizationForm.FormD)[0];
        return letter is >= ' ' and <= '~' ? letter : 'n';
    }

    private static byte[] Encode(string text)
    {
        var bytes = new byte[text.Length];
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is (>= ' ' and <= '~') or (>= '\u00a0' and <= '\u00ff'))
            {
                bytes[i] = (byte)c;
            }
            else if (c != '\0' && Extra.IndexOf(c, StringComparison.Ordinal) is >= 0 and var at)
            {
                bytes[i] = (byte)(128 + at);
            }
            else
            {
                // Outside these fonts: the letter without its accent where there is one, a question mark otherwise.
                var plain = c.ToString().Normalize(NormalizationForm.FormD)[0];
                bytes[i] = plain is >= ' ' and <= '~' ? (byte)plain : (byte)'?';
            }
        }

        return bytes;
    }

    private static void Ascii(Stream stream, string text) => stream.Write(Encoding.Latin1.GetBytes(text));
}
