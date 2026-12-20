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
    /// <summary>Pictures are decoded no larger than this on either side: sharp on a full HD projector.</summary>
    private const int DecodeSize = 1920;
    private static readonly ConcurrentDictionary<string, Entry> Cache = new(StringComparer.Ordinal);
    private static readonly Lock TrimGate = new();
    private static long _clock;

    /// <summary>A picture that could not be loaded is tried again on a use this long after (a USB stick put in later).</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(10);

    private sealed class Entry(Lazy<Task<Bitmap?>> load)
    {
        public Lazy<Task<Bitmap?>> Load { get; } = load;

        public long Created { get; } = Environment.TickCount64;

        public bool Failed => Load.IsValueCreated && Load.Value.IsCompletedSuccessfully && Load.Value.Result is null;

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

    /// <summary>
    /// Forgets that the picture could not be loaded (its file is back), so the next use loads it; views showing it
    /// are told to draw again. A loaded picture is kept.
    /// </summary>
    public static void Forget(string path)
    {
        if (Cache.TryGetValue(path, out var entry) && entry.Failed && Cache.TryRemove(new KeyValuePair<string, Entry>(path, entry)))
        {
            ImageLoaded?.Invoke(null, path);
        }
    }

    private static Entry NewEntry(string path)
    {
        Lazy<Task<Bitmap?>>? lazy = null;
        lazy = new Lazy<Task<Bitmap?>>(() =>
        {
            var load = LoadAsync(path);

            // Only once the load has completed: announced from inside it, the picture could still count as not
            // loaded, so a view asking for it got nothing and Trim counted it as no bytes.
            load.ContinueWith(
                _ => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    // Waits for the entry to hold this load, when it was started on another thread.
                    _ = lazy!.Value;
                    Trim(path);
                    ImageLoaded?.Invoke(null, path);
                }),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            return load;
        });
        return new Entry(lazy);
    }

    private static Task<Bitmap?> Use(string path)
    {
        var entry = Cache.GetOrAdd(path, NewEntry);
        if (entry.Failed && Environment.TickCount64 - entry.Created > RetryAfter.TotalMilliseconds)
        {
            var fresh = NewEntry(path);
            entry = Cache.TryUpdate(path, fresh, entry) ? fresh : Cache.GetOrAdd(path, NewEntry);
        }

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
    /// Decodes the picture at <paramref name="path"/> with Skia: no larger than <see cref="DecodeSize"/> on either side,
    /// turned upright when a phone or camera stored it sideways with an EXIF orientation tag (Quelea #74). The size
    /// comes from the file header, and JPEGs are decoded straight at a reduced scale, so a 24-megapixel photo is
    /// never decoded at full size. Returns null when Skia cannot read the file.
    /// </summary>
    internal static Bitmap? Decode(string path)
    {
        using var upright = DecodeUpright(path, DecodeSize);
        return upright is null ? null : ToAvalonia(upright);
    }

    /// <summary>The picture as a JPEG of at most <paramref name="maxSize"/> pixels on either side, for phones; null when it cannot be read.</summary>
    internal static byte[]? ToJpeg(string path, int maxSize)
    {
        using var picture = DecodeUpright(path, maxSize);
        using var data = picture?.Encode(SKEncodedImageFormat.Jpeg, 82);
        return data?.ToArray();
    }

    private static SKBitmap? DecodeUpright(string path, int maxSize)
    {
        using var codec = SKCodec.Create(path);
        if (codec is null)
        {
            return null;
        }

        var origin = codec.EncodedOrigin;
        var swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var full = codec.Info;
        var scale = Math.Min(1.0, (double)maxSize / Math.Max(full.Width, full.Height));
        var targetWidth = Math.Max(1, (int)Math.Round(full.Width * scale));
        var targetHeight = Math.Max(1, (int)Math.Round(full.Height * scale));

        var decoded = DecodeAtLeast(codec, targetWidth, targetHeight);
        if (decoded is null)
        {
            return null;
        }

        // Down to the exact size with good filtering (JPEG scaling only goes in steps of 1/2, 1/4 and 1/8).
        if (decoded.Width > targetWidth
            && decoded.Resize(new SKImageInfo(targetWidth, targetHeight, SKColorType.Bgra8888, SKAlphaType.Premul), new SKSamplingOptions(SKCubicResampler.Mitchell)) is { } sized)
        {
            decoded.Dispose();
            decoded = sized;
        }

        if (origin is SKEncodedOrigin.TopLeft)
        {
            return decoded;
        }

        using var source = decoded;

        float w = source.Width, h = source.Height;

        // Maps a source pixel (x, y) to its upright position: dst = (a*x + b*y + c, d*x + e*y + f).
        var matrix = origin switch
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

        var upright = new SKBitmap(new SKImageInfo(swap ? source.Height : source.Width, swap ? source.Width : source.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(upright))
        {
            canvas.SetMatrix(matrix);
            canvas.DrawBitmap(source, 0, 0);
        }

        return upright;
    }

    // The smallest decode the codec offers that is still at least the target size: JPEGs decode at 1/8, 1/4 or 1/2
    // scale for a fraction of the work; other formats decode at full size.
    private static SKBitmap? DecodeAtLeast(SKCodec codec, int targetWidth, int targetHeight)
    {
        var full = codec.Info;
        foreach (var step in (float[])[0.125f, 0.25f, 0.5f])
        {
            var dims = codec.GetScaledDimensions(step);
            if (dims.Width >= targetWidth && dims.Height >= targetHeight && dims.Width < full.Width)
            {
                var bitmap = new SKBitmap(new SKImageInfo(dims.Width, dims.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
                if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) is SKCodecResult.Success or SKCodecResult.IncompleteInput)
                {
                    return bitmap;
                }

                bitmap.Dispose();
                break;
            }
        }

        var whole = new SKBitmap(new SKImageInfo(full.Width, full.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        if (codec.GetPixels(whole.Info, whole.GetPixels()) is SKCodecResult.Success or SKCodecResult.IncompleteInput)
        {
            return whole;
        }

        whole.Dispose();
        return null;
    }

    // Avalonia copies the pixels: no encoding to PNG and decoding again.
    private static Bitmap ToAvalonia(SKBitmap bitmap) =>
        new(Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul, bitmap.GetPixels(),
            new Avalonia.PixelSize(bitmap.Width, bitmap.Height), new Avalonia.Vector(96, 96), bitmap.RowBytes);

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

                if (Decode(path) is { } decoded)
                {
                    return decoded;
                }

                // A format Skia's codecs do not read: let Avalonia try, at projector width.
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920);
                Bitmap? bitmap = new Bitmap(stream);
                if (bitmap.PixelSize.Width > DecodeSize)
                {
                    stream.Position = 0;
                    bitmap.Dispose();
                    bitmap = Bitmap.DecodeToWidth(stream, DecodeSize, BitmapInterpolationMode.HighQuality);
                }

                return bitmap;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
            {
                return null;
            }
        });
    }
}
