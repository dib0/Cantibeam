using Cantibeam.App.Services;

namespace Cantibeam.App.Tests.Services;

public sealed class ImageCacheTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-images-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // A decoder may still hold a file for a moment; the temp folder is cleaned up eventually.
        }
    }

    private string PathFor(string name) => Path.Combine(_dir, name);

    [Fact]
    public Task Images_load_in_the_background_and_announce_themselves() => UI.Run(async () =>
    {
        var path = TestFiles.Png(PathFor("small.png"), 40, 20);
        var loaded = new List<string>();
        void OnLoaded(object? sender, string p) => loaded.Add(p);
        ImageCache.ImageLoaded += OnLoaded;
        try
        {
            Assert.Null(ImageCache.TryGet(null));
            Assert.Null(ImageCache.TryGet(string.Empty));

            var first = ImageCache.TryGet(path);
            var bitmap = await ImageCache.GetAsync(path);
            Assert.NotNull(bitmap);
            Assert.Equal(40, bitmap.PixelSize.Width);
            await UI.WaitFor(() => loaded.Contains(path), what: "the ImageLoaded event");
            Assert.Same(bitmap, ImageCache.TryGet(path));
            Assert.True(first is null || ReferenceEquals(first, bitmap));
        }
        finally
        {
            ImageCache.ImageLoaded -= OnLoaded;
        }
    });

    [Fact]
    public Task A_picture_missing_at_first_is_loaded_once_it_is_there() => UI.Run(async () =>
    {
        var path = PathFor("later.png");
        Assert.Null(await ImageCache.GetAsync(path));

        // The file arrives (a USB stick put in): told so, the cache loads it and views are asked to draw again.
        TestFiles.Png(path, 40, 20);
        var told = new List<string>();
        void OnLoaded(object? sender, string p) => told.Add(p);
        ImageCache.ImageLoaded += OnLoaded;
        try
        {
            ImageCache.Forget(path);
            Assert.Contains(path, told);
            Assert.Equal(40, (await ImageCache.GetAsync(path))!.PixelSize.Width);

            // A loaded picture is not forgotten.
            told.Clear();
            ImageCache.Forget(path);
            Assert.Empty(told);
            Assert.True(ImageCache.IsCached(path));
        }
        finally
        {
            ImageCache.ImageLoaded -= OnLoaded;
        }
    });

    [Fact]
    public void A_file_is_looked_for_without_waiting_long()
    {
        var path = TestFiles.Png(PathFor("here.png"));
        Assert.True(FileProbe.Exists(path));
        Assert.False(FileProbe.Exists(PathFor("gone.png")));
        Assert.Equal(TimeSpan.FromMilliseconds(250), FileProbe.Wait);
    }

    [Fact]
    public Task Large_images_are_scaled_to_projector_width() => UI.Run(async () =>
    {
        var bitmap = await ImageCache.GetAsync(TestFiles.Png(PathFor("wide.png"), 2400, 300));
        Assert.Equal(1920, bitmap!.PixelSize.Width);
    });

    [Fact]
    public Task Missing_and_damaged_files_give_no_image() => UI.Run(async () =>
    {
        Assert.Null(await ImageCache.GetAsync(PathFor("missing.png")));
        var damaged = PathFor("damaged.png");
        await File.WriteAllTextAsync(damaged, "not an image", TestContext.Current.CancellationToken);
        Assert.Null(await ImageCache.GetAsync(damaged));
    });

    [Theory]
    [InlineData(1, 60, 20)]
    [InlineData(2, 60, 20)]
    [InlineData(3, 60, 20)]
    [InlineData(4, 60, 20)]
    [InlineData(5, 20, 60)]
    [InlineData(6, 20, 60)]
    [InlineData(7, 20, 60)]
    [InlineData(8, 20, 60)]
    public Task Phone_photos_are_turned_upright(int orientation, int width, int height) => UI.Run(async () =>
    {
        var path = TestFiles.JpegWithOrientation(PathFor($"photo{orientation}.jpg"), 60, 20, (ushort)orientation);
        var bitmap = await ImageCache.GetAsync(path);
        Assert.Equal(width, bitmap!.PixelSize.Width);
        Assert.Equal(height, bitmap.PixelSize.Height);
    });

    [Theory]
    [InlineData(1, "left")]
    [InlineData(2, "right")]
    [InlineData(3, "right")]
    [InlineData(4, "left")]
    [InlineData(5, "top")]
    [InlineData(6, "top")]
    [InlineData(7, "bottom")]
    [InlineData(8, "bottom")]
    public Task The_left_of_a_phone_photo_ends_up_where_it_belongs(int orientation, string redSide) => UI.Run(async () =>
    {
        // Large enough to be scaled down while it is turned.
        var path = TestFiles.JpegWithOrientation(PathFor($"sides{orientation}.jpg"), 4800, 1600, (ushort)orientation, twoColours: true);
        var bitmap = (await ImageCache.GetAsync(path))!;
        var size = bitmap.PixelSize;
        Assert.Equal(1920, Math.Max(size.Width, size.Height));
        var (x, y) = redSide switch
        {
            "left" => (size.Width / 8, size.Height / 2),
            "right" => (size.Width * 7 / 8, size.Height / 2),
            "top" => (size.Width / 2, size.Height / 8),
            _ => (size.Width / 2, size.Height * 7 / 8),
        };
        var (ox, oy) = (size.Width - 1 - x, size.Height - 1 - y);
        Assert.True(IsRed(Pixel(bitmap, x, y)), $"{redSide} is not red: {Pixel(bitmap, x, y)}");
        Assert.False(IsRed(Pixel(bitmap, ox, oy)), "the other side is red too");
    });

    private static bool IsRed(Avalonia.Media.Color c) => c.R > 200 && c.B < 80;

    private static Avalonia.Media.Color Pixel(Avalonia.Media.Imaging.Bitmap bitmap, int x, int y)
    {
        var buffer = new byte[4];
        unsafe
        {
            fixed (byte* p = buffer)
            {
                bitmap.CopyPixels(new Avalonia.PixelRect(x, y, 1, 1), (nint)p, 4, 4);
            }
        }

        return bitmap.Format == Avalonia.Platform.PixelFormat.Rgba8888
            ? Avalonia.Media.Color.FromRgb(buffer[0], buffer[1], buffer[2])
            : Avalonia.Media.Color.FromRgb(buffer[2], buffer[1], buffer[0]);
    }

    [Fact]
    public Task A_large_turned_photo_is_scaled_too() => UI.Run(async () =>
    {
        var path = TestFiles.JpegWithOrientation(PathFor("big.jpg"), 2200, 100, 3);
        var bitmap = await ImageCache.GetAsync(path);
        Assert.Equal(1920, bitmap!.PixelSize.Width);
    });

    [Fact]
    public Task The_cache_stays_bounded() => UI.Run(async () =>
    {
        var paths = Enumerable.Range(0, 60).Select(i => PathFor($"none{i}.png")).ToList();
        foreach (var path in paths)
        {
            Assert.Null(await ImageCache.GetAsync(path));
        }

        // Still answers for every path after old entries were dropped.
        Assert.Null(await ImageCache.GetAsync(paths[0]));
    });

    [Fact]
    public Task A_picture_is_ready_when_it_is_announced() => UI.Run(async () =>
    {
        var paths = Enumerable.Range(0, 200).Select(i => TestFiles.Png(PathFor($"ready{i}.png"), 4, 4)).ToHashSet(StringComparer.Ordinal);
        var announced = 0;
        var missing = 0;
        void OnLoaded(object? sender, string path)
        {
            if (paths.Contains(path))
            {
                announced++;
                missing += ImageCache.IsCached(path) ? 0 : 1;
            }
        }

        ImageCache.ImageLoaded += OnLoaded;
        try
        {
            foreach (var path in paths)
            {
                ImageCache.TryGet(path);
            }

            await UI.WaitFor(() => announced == paths.Count, what: "every picture to be announced");
            Assert.Equal(0, missing);
        }
        finally
        {
            ImageCache.ImageLoaded -= OnLoaded;
        }
    });

    [Fact]
    public Task Decoded_pictures_stay_within_the_memory_budget_dropping_the_least_recently_used() => UI.Run(async () =>
    {
        var paths = Enumerable.Range(0, 26).Select(i => TestFiles.Png(PathFor($"full{i}.png"), 1920, 1080)).ToList();
        foreach (var path in paths)
        {
            Assert.NotNull(await ImageCache.GetAsync(path));
            UI.Pump();
        }

        // 26 full-HD pictures are over 200 MB decoded; the oldest went, the newest stayed.
        await UI.WaitFor(() => ImageCache.CachedBytes <= ImageCache.MaxBytes, what: "the cache to be trimmed");
        Assert.True(ImageCache.CachedBytes <= ImageCache.MaxBytes, $"{ImageCache.CachedBytes} bytes cached");
        Assert.False(ImageCache.IsCached(paths[0]));
        Assert.True(ImageCache.IsCached(paths[^1]));
    });
}
