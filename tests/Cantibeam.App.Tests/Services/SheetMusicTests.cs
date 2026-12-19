using Cantibeam.App.Services;
using Cantibeam.App.Tests.ViewModels;
using Cantibeam.Core.Schedules;
using SkiaSharp;

namespace Cantibeam.App.Tests.Services;

public class SheetMusicTests
{
    // Rows of 'x' (music) and '.' (white).
    private static int[] Rows(string rows) => [.. rows.Select(c => c == 'x' ? 100 : 0)];

    [Fact]
    public void Music_is_cut_in_the_widest_space_near_the_end()
    {
        // Two systems of a staff, a little space and words; a wide space between them.
        Assert.Equal([(0, 5), (9, 5)], SheetMusicCutter.Parts(Rows("xxx.x....xxx.x"), 10));
        Assert.Equal([(0, 14)], SheetMusicCutter.Parts(Rows("xxx.x....xxx.x"), 14));
        Assert.Equal([(2, 3)], SheetMusicCutter.Parts(Rows("..xxx"), 10));
        Assert.Empty(SheetMusicCutter.Parts(Rows("...."), 2));

        // No white at all: still parts that fit, with nothing lost.
        var solid = SheetMusicCutter.Parts(Rows(new string('x', 25)), 10);
        Assert.All(solid, p => Assert.InRange(p.Height, 1, 10));
        Assert.Equal(25, solid.Sum(p => p.Height));
    }

    /// <summary>A page of 800 x 1131 with black bars as staves.</summary>
    private static string Page(string path, int systems)
    {
        using var bitmap = new SKBitmap(800, 1131, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            using var paint = new SKPaint { Color = SKColors.Black };
            for (var i = 0; i < systems; i++)
            {
                canvas.DrawRect(100, 100 + i * 180, 600, 90, paint);
            }
        }

        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    [Fact]
    public Task A_picture_becomes_wide_slides_and_is_made_once() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var folder = h.Data.Services.Paths.Root;
        var pages = await h.Data.Services.Presentations.PrepareSheetAsync(Page(Path.Combine(folder, "a.png"), 5), TestContext.Current.CancellationToken);
        Assert.Equal(2, pages.Count);
        foreach (var page in pages)
        {
            using var slide = SKBitmap.Decode(page);
            Assert.Equal((1920, 1080), (slide.Width, slide.Height));
            Assert.Equal(SKColors.White, slide.GetPixel(5, 5));
        }

        Assert.Equal(pages, await h.Data.Services.Presentations.PrepareSheetAsync(Path.Combine(folder, "a.png"), TestContext.Current.CancellationToken));
        var empty = await Assert.ThrowsAsync<PresentationException>(() => h.Data.Services.Presentations.PrepareSheetAsync(TestFiles.Pdf(Path.Combine(folder, "b.pdf"), (200, 300)), TestContext.Current.CancellationToken));
        Assert.Equal("The sheet music is empty.", empty.Message);
        await File.WriteAllTextAsync(Path.Combine(folder, "c.png"), "no picture", TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<PresentationException>(() => h.Data.Services.Presentations.PrepareSheetAsync(Path.Combine(folder, "c.png"), TestContext.Current.CancellationToken));
    });

    [Fact]
    public Task A_song_shows_its_sheet_music_and_the_library_remembers_it() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        await h.AddSongToScheduleAsync("Psalm 42");
        var song = Assert.IsType<SongItem>(h.Vm.SelectedScheduleItem);
        Assert.False(h.Vm.IsSheetMusicShown);

        // Cancelled: nothing changes.
        await h.Vm.ToggleSheetMusicCommand.ExecuteAsync(null);
        Assert.False(song.ShowSheetMusic);

        h.Dialogs.OpenFileResults.Enqueue(Page(Path.Combine(h.Data.Services.Paths.Root, "psalm.png"), 5));
        await h.Vm.ToggleSheetMusicCommand.ExecuteAsync(null);
        Assert.True(h.Vm.IsSheetMusicShown);
        await h.Vm.RunServiceCheckAsync();
        Assert.Equal(2, song.SheetPages.Count);
        Assert.Equal(2, h.Vm.Preview.Slides.Count);
        Assert.NotNull(h.Vm.Preview.Slides[0].ImagePath);
        Assert.StartsWith(h.Data.Services.Paths.SheetMusicDirectory, song.SheetMusic!, StringComparison.Ordinal);

        // The words come back when it is turned off.
        await h.Vm.ToggleSheetMusicCommand.ExecuteAsync(null);
        Assert.NotEmpty(h.Vm.Preview.Slides[0].Lines);
        Assert.Empty(song.Files);

        // The same song on another day: without asking again.
        await h.SelectLibrarySongAsync("Psalm 42");
        await h.Vm.AddSelectedSongCommand.ExecuteAsync(null);
        var again = Assert.IsType<SongItem>(h.Vm.SelectedScheduleItem);
        await h.Vm.ToggleSheetMusicCommand.ExecuteAsync(null);
        Assert.Equal(song.SheetMusic, again.SheetMusic);

        // Another file: the first stays while an item shows it.
        h.Dialogs.OpenFileResults.Enqueue(Page(Path.Combine(h.Data.Services.Paths.Root, "new.png"), 1));
        await h.Vm.ChooseSheetMusicCommand.ExecuteAsync(null);
        Assert.NotEqual(song.SheetMusic, again.SheetMusic);
        Assert.True(File.Exists(song.SheetMusic));
    });
}
