using SkiaSharp;

namespace Cantibeam.App.Services;

/// <summary>
/// Makes slides of sheet music. A whole page is too small to sing from on a wide screen: the white border is cut
/// off, and the page is cut between its staves into parts as wide as the screen.
/// </summary>
public static class SheetMusicCutter
{
    private const int Width = 1920;
    private const int Height = 1080;

    /// <summary>The part of the slide the music may fill; the rest is a white border.</summary>
    private const double Filled = 0.94;

    /// <summary>A pixel darker than this belongs to the music.</summary>
    private const int Dark = 190;

    /// <summary>Writes the slides of <paramref name="pages"/> to <paramref name="folder"/> as PNG files; returns their paths.</summary>
    public static List<string> Write(IEnumerable<SKBitmap> pages, string folder, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pages);
        var files = new List<string>();
        foreach (var source in pages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var page = OnWhite(source);
            if (Content(page) is not { } content)
            {
                continue; // An empty page.
            }

            var scale = Math.Min(Width * Filled / content.Width, 2);
            var parts = Parts(Ink(page, content), (int)(Height * Filled / scale));
            foreach (var (top, height) in parts)
            {
                var from = new SKRect(content.Left, content.Top + top, content.Right, content.Top + top + height);
                var (w, h) = ((float)(from.Width * scale), (float)(from.Height * scale));
                using var slide = new SKBitmap(Width, Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
                using (var canvas = new SKCanvas(slide))
                using (var image = SKImage.FromBitmap(page))
                {
                    canvas.Clear(SKColors.White);
                    canvas.DrawImage(image, from, SKRect.Create((Width - w) / 2, (Height - h) / 2, w, h), new SKSamplingOptions(SKCubicResampler.Mitchell));
                }

                var file = Path.Combine(folder, $"{files.Count + 1:D3}.png");
                using (var data = slide.Encode(SKEncodedImageFormat.Png, 100))
                using (var stream = File.Create(file))
                {
                    data.SaveTo(stream);
                }

                files.Add(file);
            }
        }

        return files;
    }

    /// <summary>
    /// Cuts rows into parts of at most <paramref name="max"/> rows, in the widest white space near the end of each
    /// part: that is between two systems, and not between a staff and its words.
    /// </summary>
    /// <param name="ink">The number of dark pixels in each row.</param>
    public static IReadOnlyList<(int Top, int Height)> Parts(IReadOnlyList<int> ink, int max)
    {
        ArgumentNullException.ThrowIfNull(ink);
        max = Math.Max(1, max);
        var parts = new List<(int, int)>();
        var start = 0;
        while (true)
        {
            while (start < ink.Count && ink[start] <= 1)
            {
                start++;
            }

            if (start >= ink.Count)
            {
                return parts;
            }

            if (ink.Count - start <= max)
            {
                parts.Add((start, ink.Count - start));
                return parts;
            }

            var cut = Cut(ink, start + max * 35 / 100, start + max);
            var end = cut;
            while (end > start + 1 && ink[end - 1] <= 1)
            {
                end--;
            }

            parts.Add((start, end - start));
            start = Math.Max(cut, start + 1);
        }
    }

    private static int Cut(IReadOnlyList<int> ink, int from, int to)
    {
        var gaps = new List<(int Middle, int Size)>();
        for (var row = from; row < to; row++)
        {
            var first = row;
            while (row < to && ink[row] <= 1)
            {
                row++;
            }

            if (row > first)
            {
                gaps.Add(((first + row) / 2, row - first));
            }
        }

        if (gaps.Count > 0)
        {
            var widest = gaps.Max(g => g.Size);
            return gaps.Last(g => g.Size >= widest * 0.7).Middle;
        }

        // No white space at all: the row with the least on it.
        return Enumerable.Range(from, to - from).Reverse().MinBy(row => ink[row]);
    }

    // Transparent pictures would be black on black.
    private static SKBitmap OnWhite(SKBitmap source)
    {
        var page = new SKBitmap(source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(page);
        canvas.Clear(SKColors.White);
        canvas.DrawBitmap(source, 0, 0);
        return page;
    }

    private static bool IsDark(ReadOnlySpan<byte> pixels, int at) => pixels[at] + pixels[at + 1] + pixels[at + 2] < 3 * Dark;

    private static SKRectI? Content(SKBitmap page)
    {
        var pixels = page.GetPixelSpan();
        var (left, top, right, bottom) = (int.MaxValue, int.MaxValue, -1, -1);
        for (var y = 0; y < page.Height; y++)
        {
            for (var x = 0; x < page.Width; x++)
            {
                if (IsDark(pixels, y * page.RowBytes + x * 4))
                {
                    (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), y);
                }
            }
        }

        return right < 0 ? null : new SKRectI(left, top, right + 1, bottom + 1);
    }

    private static int[] Ink(SKBitmap page, SKRectI content)
    {
        var pixels = page.GetPixelSpan();
        var ink = new int[content.Height];
        for (var y = 0; y < ink.Length; y++)
        {
            for (var x = content.Left; x < content.Right; x++)
            {
                ink[y] += IsDark(pixels, (content.Top + y) * page.RowBytes + x * 4) ? 1 : 0;
            }
        }

        return ink;
    }
}
