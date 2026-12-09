using System.Collections.Concurrent;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace Cantibeam.App.Services;

/// <summary>
/// Decodes images off the UI thread, downscaled to projector size, and caches them.
/// Callers get null until the image is ready and are notified through <see cref="ImageLoaded"/>.
/// The cache keeps at most <see cref="MaxBytes"/> of decoded pictures (about 20 at full HD) and drops the
/// least recently used first. A dropped picture is not disposed: a view still showing it keeps it
/// (see <c>SlideView</c>), so the screen never goes blank while it is decoded again.
/// </summary>
public static class ImageCache
{
    public const long MaxBytes = 160L * 1024 * 1024;
    private const int MaxEntries = 256;
    private const int DecodeWidth = 1920;
    private static readonly ConcurrentDictionary<string, Entry> Cache = new(StringComparer.Ordinal);
    private static readonly Lock TrimGate = new();
    private static long _clock;

    private sealed class Entry(Lazy<Task<Bitmap?>> load)
    {
        public Lazy<Task<Bitmap?>> Load { get; } = load;

        public long LastUsed;

        public long Bytes => Load.IsValueCreated && Load.Value.IsCompletedSuccessfully && Load.Value.Result is { } b
            ? (long)b.PixelSize.Width * b.PixelSize.Height * 4
            : 0;
    }

    public static event EventHandler<string>? ImageLoaded;

    /// <summary>Decoded bytes held now.</summary>
    public static long CachedBytes => Cache.Values.Sum(e => e.Bytes);

    /// <summary>Entries held now, loaded or not.</summary>
    public static int Count => Cache.Count;

    /// <summary>Whether the picture is decoded and held, without counting as a use.</summary>
    public static bool IsCached(string path) =>
        Cache.TryGetValue(path, out var entry) && entry.Load.IsValueCreated && entry.Load.Value.IsCompletedSuccessfully && entry.Load.Value.Result is not null;

    public static Bitmap? TryGet(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        var task = Use(path);
        return task.IsCompletedSuccessfully ? task.Result : null;
    }

    public static Task<Bitmap?> GetAsync(string path) => Use(path);

    private static Task<Bitmap?> Use(string path)
    {
        var entry = Cache.GetOrAdd(path, p => new Entry(new Lazy<Task<Bitmap?>>(() => LoadAsync(p))));
        Interlocked.Exchange(ref entry.LastUsed, Interlocked.Increment(ref _clock));
        return entry.Load.Value;
    }

    /// <summary>Drops the least recently used entries until the cache is within its bounds.</summary>
    private static void Trim(string keep)
    {
        lock (TrimGate)
        {
            var entries = Cache.ToArray();
            var bytes = entries.Sum(e => e.Value.Bytes);
            var count = entries.Length;
            foreach (var (path, entry) in entries.OrderBy(e => Interlocked.Read(ref e.Value.LastUsed)))
            {
                if (bytes <= MaxBytes && count <= MaxEntries)
                {
                    break;
                }

                if (string.Equals(path, keep, StringComparison.Ordinal) || !entry.Load.IsValueCreated || !entry.Load.Value.IsCompleted)
                {
                    continue;
                }

                if (Cache.TryRemove(new KeyValuePair<string, Entry>(path, entry)))
                {
                    bytes -= entry.Bytes;
                    count--;
                }
            }
        }
    }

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
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    Trim(path);
                    ImageLoaded?.Invoke(null, path);
                });
            }
        });
    }
}
