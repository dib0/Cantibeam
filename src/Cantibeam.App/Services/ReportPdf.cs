using System.Globalization;
using Cantibeam.Core.Reports;
using SkiaSharp;

namespace Cantibeam.App.Services;

/// <summary>
/// Writes a report as a PDF file, with SkiaSharp's PDF backend (already part of the program through Avalonia),
/// so no other library is needed. A4, landscape when the columns need it; the column titles repeat on every page,
/// and fonts are embedded, with a fallback font for characters the main font lacks.
/// </summary>
public static class ReportPdf
{
    private const float Margin = 40;
    private const float RowHeight = 18;
    private const float TextSize = 9.5f;

    public static void Write(ReportTable table, Stream output, string? subtitle = null)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(output);
        var wide = table.Columns.Sum(c => c.Width) > 640;
        var (pageWidth, pageHeight) = wide ? (842f, 595f) : (595f, 842f);
        var usable = pageWidth - 2 * Margin;
        var scale = usable / (float)table.Columns.Sum(c => c.Width);
        var widths = table.Columns.Select(c => (float)c.Width * scale).ToArray();

        // One font, drawn thicker for bold: the PDF backend embeds whole fonts, so each one adds its full size.
        using var typeface = BaseTypeface();
        using var textPaint = new SKPaint { Color = new SKColor(0x20, 0x20, 0x20), IsAntialias = true };
        using var mutedPaint = new SKPaint { Color = new SKColor(0x6B, 0x72, 0x80), IsAntialias = true };
        using var headerFill = new SKPaint { Color = new SKColor(0xE5, 0xE7, 0xEB) };
        using var stripeFill = new SKPaint { Color = new SKColor(0xF5, 0xF6, 0xF8) };
        using var linePaint = new SKPaint { Color = new SKColor(0xC8, 0xCC, 0xD2), StrokeWidth = 0.6f };

        const float firstTop = Margin + 66;
        const float laterTop = Margin;
        var bottom = pageHeight - Margin - 20;
        int RowsOn(float top) => Math.Max(1, (int)((bottom - top - RowHeight) / RowHeight));
        var pages = 1;
        for (var left = table.Rows.Count - RowsOn(firstTop); left > 0; left -= RowsOn(laterTop))
        {
            pages++;
        }

        using var document = SKDocument.CreatePdf(output, new SKDocumentPdfMetadata
        {
            Title = table.Title,
            Creator = "Cantibeam",
            Producer = "Cantibeam",
            RasterDpi = 300,
        });

        var row = 0;
        for (var page = 1; page <= pages; page++)
        {
            var canvas = document.BeginPage(pageWidth, pageHeight);
            var y = laterTop;
            if (page == 1)
            {
                DrawText(canvas, table.Title, Margin, Margin + 18, 18, typeface, textPaint, usable, bold: true);
                DrawText(canvas, table.Period, Margin, Margin + 38, 11, typeface, mutedPaint, usable);
                if (!string.IsNullOrWhiteSpace(subtitle))
                {
                    DrawText(canvas, subtitle, Margin, Margin + 54, 9, typeface, mutedPaint, usable);
                }

                y = firstTop;
            }

            // Column titles on every page.
            canvas.DrawRect(Margin, y, usable, RowHeight, headerFill);
            DrawRow(canvas, [.. table.Columns.Select(c => c.Header)], y, textPaint, bold: true);
            y += RowHeight;

            var end = Math.Min(table.Rows.Count, row + RowsOn(page == 1 ? firstTop : laterTop));
            for (; row < end; row++)
            {
                if (row % 2 == 1)
                {
                    canvas.DrawRect(Margin, y, usable, RowHeight, stripeFill);
                }

                DrawRow(canvas, [.. Enumerable.Range(0, table.Columns.Count).Select(c => table.Display(row, c))], y, textPaint, bold: false);
                y += RowHeight;
            }

            canvas.DrawLine(Margin, y, Margin + usable, y, linePaint);
            var footer = Loc.F("Page {0} of {1}", page, pages);
            using (var font = new SKFont(typeface, 8))
            {
                canvas.DrawText(footer, pageWidth - Margin, pageHeight - Margin, SKTextAlign.Right, font, mutedPaint);
                canvas.DrawText(DateTime.Now.ToString("g", CultureInfo.CurrentCulture), Margin, pageHeight - Margin, SKTextAlign.Left, font, mutedPaint);
            }

            document.EndPage();
        }

        document.Close();

        void DrawRow(SKCanvas canvas, string[] cells, float top, SKPaint paint, bool bold)
        {
            var x = Margin;
            for (var i = 0; i < cells.Length; i++)
            {
                var room = widths[i] - 8;
                if (table.Columns[i].AlignRight)
                {
                    DrawText(canvas, cells[i], x + widths[i] - 4, top + 12.5f, TextSize, typeface, paint, room, SKTextAlign.Right, bold);
                }
                else
                {
                    DrawText(canvas, cells[i], x + 4, top + 12.5f, TextSize, typeface, paint, room, bold: bold);
                }

                x += widths[i];
            }
        }
    }

    /// <summary>Writes the report to <paramref name="path"/> (through a temporary file, so a failure leaves no half file).</summary>
    public static void Save(ReportTable table, string path, string? subtitle = null)
    {
        var temp = path + ".partial";
        try
        {
            using (var file = File.Create(temp))
            {
                Write(table, file, subtitle);
            }

            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    // Small fonts first (Trebuchet MS is a quarter of the size of Segoe UI or Arial); Linux has DejaVu or Noto.
    private static SKTypeface BaseTypeface()
    {
        foreach (var family in new[] { "Trebuchet MS", "DejaVu Sans", "Noto Sans", "Liberation Sans", "Segoe UI", "Arial", "Helvetica" })
        {
            if (SKFontManager.Default.MatchFamily(family, SKFontStyle.Normal) is { } typeface)
            {
                return typeface;
            }
        }

        return SKTypeface.FromFamilyName(null, SKFontStyle.Normal) ?? SKTypeface.Default;
    }

    // Text that fits the room, shortened with an ellipsis; characters the font lacks (Chinese, Arabic) come
    // from a font that has them.
    private static void DrawText(SKCanvas canvas, string text, float x, float y, float size, SKTypeface typeface, SKPaint paint, float room, SKTextAlign align = SKTextAlign.Left, bool bold = false)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        using var fallback = Fallback(typeface, text);
        using var font = new SKFont(fallback ?? typeface, size) { Embolden = bold };
        if (font.MeasureText(text) > room)
        {
            var cut = text.Length;
            while (cut > 0 && font.MeasureText(string.Concat(text.AsSpan(0, cut), "…")) > room)
            {
                cut--;
            }

            text = string.Concat(text.AsSpan(0, cut).TrimEnd(), "…");
        }

        canvas.DrawText(text, x, y, align, font, paint);
    }

    private static SKTypeface? Fallback(SKTypeface typeface, string text)
    {
        using var font = new SKFont(typeface);
        if (font.ContainsGlyphs(text))
        {
            return null;
        }

        var missing = text.EnumerateRunes().FirstOrDefault(r => !font.ContainsGlyph(r.Value));
        return missing.Value == 0 ? null : SKFontManager.Default.MatchCharacter(typeface.FamilyName, typeface.FontStyle, null, missing.Value);
    }
}
