using Cantibeam.Core.Schedules;

namespace Cantibeam.Tests;

public sealed class ImageGroupTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-group-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void An_image_group_has_a_slide_per_picture_and_is_named_after_their_folder()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "Mission trip")).FullName;
        string[] files = [Path.Combine(folder, "a.jpg"), Path.Combine(folder, "b.jpg")];
        var group = new ImageGroupItem(ImageGroupItem.TitleFor(files), files);

        Assert.Equal("Mission trip", group.Title);
        var slides = group.BuildSlides(new SlideOptions());
        Assert.Equal(files, slides.Select(s => s.ImagePath));
        Assert.Equal(["a.jpg", "b.jpg"], slides.Select(s => s.Label));
    }

    [Fact]
    public async Task A_slideshow_keeps_its_timing_in_the_schedule_file()
    {
        var ct = TestContext.Current.CancellationToken;
        string[] files = [Path.Combine(_dir, "a.png"), Path.Combine(_dir, "b.png")];
        var schedule = new Schedule();
        schedule.Items.Add(new ImageGroupItem("Before the service", files) { AdvanceSeconds = 12, Loop = true });
        schedule.Items.Add(new ImageGroupItem("Manual", files));
        var path = Path.Combine(_dir, "show.cbschedule");
        await ScheduleFile.SaveAsync(schedule, path, embedMedia: false, ct);

        var loaded = await ScheduleFile.LoadAsync(path, Path.Combine(_dir, "media"), ct);
        var show = (ImageGroupItem)loaded.Items[0];
        Assert.Equal(12, show.AdvanceSeconds);
        Assert.True(show.Loop);
        Assert.True(show.IsSlideshow);
        var manual = (ImageGroupItem)loaded.Items[1];
        Assert.Equal(0, manual.AdvanceSeconds);
        Assert.False(manual.Loop);
        Assert.False(manual.IsSlideshow);

        // Out of range or edited by hand.
        Assert.Equal(ImageGroupItem.MaxAdvanceSeconds, new ImageGroupItem("x", files) { AdvanceSeconds = 99999 }.AdvanceSeconds);
        Assert.Equal(0, new ImageGroupItem("x", files) { AdvanceSeconds = -5 }.AdvanceSeconds);
        var json = ReadEntry(path).Replace("\"advanceSeconds\":12", "\"advanceSeconds\":7.9", StringComparison.Ordinal);
        Assert.Contains("7.9", json, StringComparison.Ordinal);
        WriteEntry(path, json);
        Assert.Equal(7, ((ImageGroupItem)(await ScheduleFile.LoadAsync(path, Path.Combine(_dir, "media"), ct)).Items[0]).AdvanceSeconds);
        WriteEntry(path, json.Replace("7.9", "\"soon\"", StringComparison.Ordinal).Replace("\"loop\":true", "\"loop\":\"yes\"", StringComparison.Ordinal));
        var odd = (ImageGroupItem)(await ScheduleFile.LoadAsync(path, Path.Combine(_dir, "media"), ct)).Items[0];
        Assert.Equal(0, odd.AdvanceSeconds);
        Assert.False(odd.Loop);
    }

    [Fact]
    public async Task Presentations_and_announcements_keep_their_timing_in_the_schedule_file()
    {
        var ct = TestContext.Current.CancellationToken;
        var schedule = new Schedule();
        schedule.Items.Add(new PresentationItem(Path.Combine(_dir, "news.pptx")) { AdvanceSeconds = 12, Loop = true });
        schedule.Items.Add(new TextItem("News", "Coffee") { AdvanceSeconds = 7, Loop = true });
        schedule.Items.Add(new TextItem("Manual", "Tea"));
        var path = Path.Combine(_dir, "timed.cbschedule");
        await ScheduleFile.SaveAsync(schedule, path, embedMedia: false, ct);

        var loaded = await ScheduleFile.LoadAsync(path, Path.Combine(_dir, "media"), ct);
        Assert.Equal([(12, true), (7, true), (0, false)], loaded.Items.Cast<TimedItem>().Select(i => (i.AdvanceSeconds, i.Loop)));
    }

    // The schedule JSON inside a schedule file (a zip).
    private static string ReadEntry(string zipFile)
    {
        using var zip = System.IO.Compression.ZipFile.OpenRead(zipFile);
        using var reader = new StreamReader(zip.Entries.First(e => e.FullName.EndsWith(".json", StringComparison.Ordinal)).Open());
        return reader.ReadToEnd();
    }

    private static void WriteEntry(string zipFile, string json)
    {
        using var zip = System.IO.Compression.ZipFile.Open(zipFile, System.IO.Compression.ZipArchiveMode.Update);
        var entry = zip.Entries.First(e => e.FullName.EndsWith(".json", StringComparison.Ordinal));
        var name = entry.FullName;
        entry.Delete();
        using var writer = new StreamWriter(zip.CreateEntry(name).Open());
        writer.Write(json);
    }

    [Fact]
    public async Task Every_picture_of_a_group_is_embedded_in_saved_schedules()
    {
        var ct = TestContext.Current.CancellationToken;
        string[] files = [Path.Combine(_dir, "a.png"), Path.Combine(_dir, "b.png")];
        await File.WriteAllBytesAsync(files[0], [1], ct);
        await File.WriteAllBytesAsync(files[1], [2], ct);
        var schedule = new Schedule();
        schedule.Items.Add(new ImageGroupItem("Photos", files));
        var path = Path.Combine(_dir, "s.cbschedule");
        await ScheduleFile.SaveAsync(schedule, path, embedMedia: true, ct);
        foreach (var file in files)
        {
            File.Delete(file);
        }

        var loaded = await ScheduleFile.LoadAsync(path, Path.Combine(_dir, "media"), ct);
        var group = Assert.IsType<ImageGroupItem>(Assert.Single(loaded.Items));
        Assert.Equal("Photos", group.Title);
        Assert.Equal([1], await File.ReadAllBytesAsync(group.Paths[0], ct));
        Assert.Equal([2], await File.ReadAllBytesAsync(group.Paths[1], ct));
    }
}
