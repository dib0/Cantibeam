using Cantibeam.Core.Schedules;

namespace Cantibeam.Tests;

public sealed class PresentationItemTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-presentation-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Shows_a_waiting_slide_until_the_pages_are_rendered()
    {
        var item = new PresentationItem(Path.Combine(_dir, "service.pptx"));
        var waiting = Assert.Single(item.BuildSlides(new SlideOptions()));
        Assert.Null(waiting.ImagePath);
        Assert.Contains("Preparing", waiting.Lines[^1], StringComparison.Ordinal);

        item.Problem = "Install LibreOffice";
        Assert.Equal("Install LibreOffice", Assert.Single(item.BuildSlides(new SlideOptions())).Lines[^1]);

        item.Pages = ["a.png", "b.png"];
        var slides = item.BuildSlides(new SlideOptions());
        Assert.Equal(["a.png", "b.png"], slides.Select(s => s.ImagePath));
        Assert.Equal("Slide 2", slides[1].Label);
    }

    [Fact]
    public async Task Presentation_files_are_embedded_in_saved_schedules()
    {
        var ct = TestContext.Current.CancellationToken;
        var source = Path.Combine(_dir, "service.pdf");
        await File.WriteAllTextAsync(source, "%PDF-1.4", ct);
        var schedule = new Schedule();
        schedule.Items.Add(new PresentationItem(source) { Pages = ["x.png"] });
        var path = Path.Combine(_dir, "s.cbschedule");
        await ScheduleFile.SaveAsync(schedule, path, embedMedia: true, ct);
        File.Delete(source);

        var loaded = Assert.IsType<PresentationItem>(Assert.Single((await ScheduleFile.LoadAsync(path, Path.Combine(_dir, "media"), ct)).Items));
        Assert.Equal("%PDF-1.4", await File.ReadAllTextAsync(loaded.Path, ct));
        Assert.Empty(loaded.Pages);
    }
}
