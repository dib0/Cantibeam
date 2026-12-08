using Cantibeam.App.Services;

namespace Cantibeam.App.Tests.Services;

/// <summary>PDF pages rendered with the PDFium library that ships with Cantibeam.</summary>
public sealed class PresentationRendererTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-presentations-").FullName;
    private readonly PresentationRenderer _renderer;

    public PresentationRendererTests() => _renderer = new PresentationRenderer(Path.Combine(_dir, "cache"));

    public void Dispose()
    {
        _renderer.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private string PathFor(string name) => Path.Combine(_dir, name);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("a.PDF", true)]
    [InlineData("a.pptx", true)]
    [InlineData("a.odp", true)]
    [InlineData("a.docx", false)]
    public void Presentations_are_recognised_by_extension(string path, bool expected) =>
        Assert.Equal(expected, PresentationRenderer.IsPresentation(path));

    [Fact]
    public async Task Pages_are_rendered_once_and_then_come_from_the_cache()
    {
        var pdf = TestFiles.Pdf(PathFor("deck.pdf"), (800, 600), (300, 600));
        var pages = await _renderer.PrepareAsync(pdf, Ct);
        Assert.Equal(2, pages.Count);
        using (var first = new Avalonia.Media.Imaging.Bitmap(pages[0]))
        {
            // Scaled to fit 1920x1080.
            Assert.Equal(1440, first.PixelSize.Width);
            Assert.Equal(1080, first.PixelSize.Height);
        }

        var written = File.GetLastWriteTimeUtc(pages[0]);
        var again = await _renderer.PrepareAsync(pdf, Ct);
        Assert.Equal(pages, again);
        Assert.Equal(written, File.GetLastWriteTimeUtc(again[0]));

        // A page missing from the cache: rendered again.
        File.Delete(pages[1]);
        var redone = await _renderer.PrepareAsync(pdf, Ct);
        Assert.True(File.Exists(redone[1]));
    }

    [Fact]
    public async Task Old_unused_renderings_are_removed_once()
    {
        var root = Path.Combine(_dir, "cache", "presentations");
        var old = Directory.CreateDirectory(Path.Combine(root, "old")).FullName;
        var profile = Directory.CreateDirectory(Path.Combine(root, "libreoffice-profile")).FullName;
        Directory.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-90));
        Directory.SetLastWriteTimeUtc(profile, DateTime.UtcNow.AddDays(-90));

        await _renderer.PrepareAsync(TestFiles.Pdf(PathFor("a.pdf"), (100, 100)), Ct);
        Assert.False(Directory.Exists(old));
        Assert.True(Directory.Exists(profile));
    }

    [Fact]
    public async Task Files_that_cannot_be_shown_say_why()
    {
        var missing = await Assert.ThrowsAsync<PresentationException>(() => _renderer.PrepareAsync(PathFor("gone.pdf"), Ct));
        Assert.Equal("The file gone.pdf was not found.", missing.Message);

        var protectedPdf = await Assert.ThrowsAsync<PresentationException>(() => _renderer.PrepareAsync(TestFiles.PasswordPdf(PathFor("secret.pdf")), Ct));
        Assert.Equal("The PDF is protected with a password.", protectedPdf.Message);

        await File.WriteAllTextAsync(PathFor("text.pdf"), "just text", Ct);
        var notPdf = await Assert.ThrowsAsync<PresentationException>(() => _renderer.PrepareAsync(PathFor("text.pdf"), Ct));
        Assert.Equal("The file is not a PDF that can be read.", notPdf.Message);

        var empty = await Assert.ThrowsAsync<PresentationException>(() => _renderer.PrepareAsync(TestFiles.Pdf(PathFor("empty.pdf")), Ct));
        Assert.Equal("The presentation has no pages.", empty.Message);

        // Nothing half-made is left in the cache.
        Assert.Empty(Directory.EnumerateDirectories(Path.Combine(_dir, "cache", "presentations")));
    }

    [Fact]
    public async Task Rendering_stops_when_cancelled()
    {
        var pdf = TestFiles.Pdf(PathFor("deck.pdf"), (100, 100));
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _renderer.PrepareAsync(pdf, cancel.Token));
        Assert.Throws<OperationCanceledException>(() => PresentationRenderer.RenderPdfToPng(pdf, 5, 100, cancel.Token));
    }

    [Fact]
    public void The_first_pages_are_rendered_small_for_the_AI_service()
    {
        var pdf = TestFiles.Pdf(PathFor("book.pdf"), (200, 400), (400, 200), (100, 100));
        var pages = PresentationRenderer.RenderPdfToPng(pdf, 2, 100, Ct);
        Assert.Equal(2, pages.Count);
        using var first = new Avalonia.Media.Imaging.Bitmap(new MemoryStream(pages[0]));
        Assert.Equal(50, first.PixelSize.Width);
        Assert.Equal(100, first.PixelSize.Height);
    }
}
