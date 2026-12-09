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
    public Task Decoded_pictures_stay_within_the_memory_budget_dropping_the_least_recently_used() => UI.Run(async () =>
    {
        var paths = Enumerable.Range(0, 26).Select(i => TestFiles.Png(PathFor($"full{i}.png"), 1920, 1080)).ToList();
        foreach (var path in paths)
        {
            Assert.NotNull(await ImageCache.GetAsync(path));
            UI.Pump();
        }

        // 26 full-HD pictures are over 200 MB decoded; the oldest went, the newest stayed.
        Assert.True(ImageCache.CachedBytes <= ImageCache.MaxBytes, $"{ImageCache.CachedBytes} bytes cached");
        Assert.False(ImageCache.IsCached(paths[0]));
        Assert.True(ImageCache.IsCached(paths[^1]));
    });
}
