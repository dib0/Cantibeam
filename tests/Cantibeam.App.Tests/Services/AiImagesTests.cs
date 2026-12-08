using Cantibeam.App.Services;
using Cantibeam.Core.Ai;

namespace Cantibeam.App.Tests.Services;

public sealed class AiImagesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-aiimages-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string PathFor(string name) => Path.Combine(_dir, name);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Pictures_and_pdf_pages_become_PNG_images_in_order()
    {
        var small = TestFiles.Png(PathFor("small.png"), 100, 50);
        var large = TestFiles.Png(PathFor("large.png"), 3136, 1000);
        var pdf = TestFiles.Pdf(PathFor("pages.pdf"), (100, 100), (100, 100));

        var images = await AiImages.LoadAsync([small, large, pdf], Ct);

        Assert.Equal(4, images.Count);
        Assert.All(images, i => Assert.Equal("image/png", i.MediaType));
        using var scaled = new Avalonia.Media.Imaging.Bitmap(new MemoryStream(images[1].Data));
        Assert.Equal(AiImages.MaxSize, scaled.PixelSize.Width);
        using var kept = new Avalonia.Media.Imaging.Bitmap(new MemoryStream(images[0].Data));
        Assert.Equal(100, kept.PixelSize.Width);
    }

    [Fact]
    public async Task At_most_the_reader_limit_is_sent()
    {
        var png = TestFiles.Png(PathFor("p.png"), 10, 10);
        var images = await AiImages.LoadAsync([.. Enumerable.Repeat(png, SongReader.MaxImages + 3)], Ct);
        Assert.Equal(SongReader.MaxImages, images.Count);
    }

    [Fact]
    public async Task Unreadable_files_are_reported_by_name()
    {
        await File.WriteAllTextAsync(PathFor("fake.jpg"), "not a picture", Ct);
        var picture = await Assert.ThrowsAsync<AiException>(() => AiImages.LoadAsync([PathFor("fake.jpg")], Ct));
        Assert.Equal("The file fake.jpg could not be read as a picture.", picture.Message);

        var missing = await Assert.ThrowsAsync<AiException>(() => AiImages.LoadAsync([PathFor("gone.png")], Ct));
        Assert.Equal("The file gone.png could not be read as a picture.", missing.Message);

        var pdf = await Assert.ThrowsAsync<AiException>(() => AiImages.LoadAsync([TestFiles.PasswordPdf(PathFor("secret.pdf"))], Ct));
        Assert.Equal("The PDF is protected with a password.", pdf.Message);
    }

    [Fact]
    public async Task Loading_stops_when_cancelled()
    {
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => AiImages.LoadAsync([PathFor("x.png")], cancel.Token));
    }
}
