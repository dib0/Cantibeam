using System.Collections.Concurrent;
using Avalonia.Media.Imaging;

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
