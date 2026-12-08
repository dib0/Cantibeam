using Avalonia;
using Avalonia.Media.Imaging;
using Cantibeam.Core.Ai;

namespace Cantibeam.App.Services;

/// <summary>Turns pictures and PDF pages into PNG images small enough to send to an AI service.</summary>
public static class AiImages
{
    /// <summary>Longest side in pixels: enough to read a songbook page, small enough for every service's limits.</summary>
    public const int MaxSize = 1568;

    public static readonly string[] PictureExtensions = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp", "*.gif"];

    /// <summary>Loads the files (pictures and PDFs) as at most <see cref="SongReader.MaxImages"/> images, in order.</summary>
    /// <exception cref="AiException">When a file cannot be read.</exception>
    public static Task<List<AiImage>> LoadAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken) =>
        Task.Run(() =>
        {
            var images = new List<AiImage>();
            foreach (var path in paths)
            {
                var left = SongReader.MaxImages - images.Count;
                if (left <= 0)
                {
                    break;
                }

                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase))
                    {
                        images.AddRange(PresentationRenderer.RenderPdfToPng(path, left, MaxSize, cancellationToken).Select(png => new AiImage(png, "image/png")));
                    }
                    else
                    {
                        images.Add(new AiImage(Picture(path), "image/png"));
                    }
                }
                catch (PresentationException ex)
                {
                    throw new AiException(ex.Message, ex);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
                {
                    throw new AiException(Loc.F("The file {0} could not be read as a picture.", Path.GetFileName(path)), ex);
                }
            }

            return images;
        }, cancellationToken);

    // Phone photos are often 4000 pixels or more: scale them down, and send every format as PNG.
    private static byte[] Picture(string path)
    {
        using var original = new Bitmap(path);
        var size = original.PixelSize;
        var scale = Math.Min(1.0, (double)MaxSize / Math.Max(size.Width, size.Height));
        using var stream = new MemoryStream();
        if (scale < 1.0)
        {
            using var scaled = original.CreateScaledBitmap(new PixelSize(Math.Max(1, (int)(size.Width * scale)), Math.Max(1, (int)(size.Height * scale))), BitmapInterpolationMode.HighQuality);
            scaled.Save(stream, PngBitmapEncoderOptions.Default);
        }
        else
        {
            original.Save(stream, PngBitmapEncoderOptions.Default);
        }

        return stream.ToArray();
    }
}
