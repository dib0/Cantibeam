using System.Collections.Concurrent;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace Cantibeam.App.Services;

/// <summary>
/// Decodes images off the UI thread, downscaled to projector size, and caches them.
/// Callers get null until the image is ready and are notified through <see cref="ImageLoaded"/>.
/// </summary>
public static class ImageCache
{
    private const int MaxEntries = 48;
    private const int DecodeWidth = 1920;
    private static readonly ConcurrentDictionary<string, Lazy<Task<Bitmap?>>> Cache = new(StringComparer.Ordinal);

    public static event EventHandler<string>? ImageLoaded;

    public static Bitmap? TryGet(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        var task = Cache.GetOrAdd(path, p => new Lazy<Task<Bitmap?>>(() => LoadAsync(p))).Value;
        return task.IsCompletedSuccessfully ? task.Result : null;
    }

    public static Task<Bitmap?> GetAsync(string path) =>
        Cache.GetOrAdd(path, p => new Lazy<Task<Bitmap?>>(() => LoadAsync(p))).Value;

    /// <summary>
    /// Photos from phones and cameras are stored sideways with an EXIF orientation tag (Quelea #74).
    /// Returns the image turned upright, or null when it needs no turning (or is not decodable here).
    /// </summary>
    private static Bitmap? LoadRotated(string path)
    {
        using var codec = SKCodec.Create(path);
        if (codec is null || codec.EncodedOrigin is SKEncodedOrigin.TopLeft)
        {
            return null;
        }

        using var source = SKBitmap.Decode(codec);
        if (source is null)
        {
            return null;
        }

        float w = source.Width, h = source.Height;
        var swap = codec.EncodedOrigin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;

        // Maps a source pixel (x, y) to its upright position: dst = (a*x + b*y + c, d*x + e*y + f).
        var matrix = codec.EncodedOrigin switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
            SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
            _ => SKMatrix.Identity,
        };

        using var upright = new SKBitmap(swap ? source.Height : source.Width, swap ? source.Width : source.Height);
        using (var canvas = new SKCanvas(upright))
        {
            canvas.SetMatrix(matrix);
            canvas.DrawBitmap(source, 0, 0);
        }

        // Hand the pixels to Avalonia as a lossless PNG, downscaled like any other image.
        using var data = upright.Encode(SKEncodedImageFormat.Png, 100);
        using var png = data.AsStream();
        return upright.Width > DecodeWidth
            ? Bitmap.DecodeToWidth(png, DecodeWidth, BitmapInterpolationMode.HighQuality)
            : new Bitmap(png);
    }

    private static Task<Bitmap?> LoadAsync(string path)
    {
        if (Cache.Count > MaxEntries)
        {
            // Simple bound: drop everything but keep the entry being requested.
            foreach (var key in Cache.Keys.Where(k => k != path).Take(Cache.Count / 2).ToArray())
            {
                Cache.TryRemove(key, out _);
            }
        }

        return Task.Run(() =>
        {
            try
            {
                if (!File.Exists(path))
                {
                    return null;
                }

                if (LoadRotated(path) is { } rotated)
                {
                    return rotated;
                }

                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920);
                Bitmap? bitmap = new Bitmap(stream);
                if (bitmap.PixelSize.Width > DecodeWidth)
                {
                    stream.Position = 0;
                    bitmap.Dispose();
                    bitmap = Bitmap.DecodeToWidth(stream, DecodeWidth, BitmapInterpolationMode.HighQuality);
                }

                return bitmap;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
            {
                return null;
            }
            finally
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() => ImageLoaded?.Invoke(null, path));
            }
        });
    }
}
