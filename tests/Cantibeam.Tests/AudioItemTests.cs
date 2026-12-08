using Cantibeam.Core.Schedules;

namespace Cantibeam.Tests;

public sealed class AudioItemTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-audio-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void An_audio_item_is_one_slide_that_plays_the_file()
    {
        var slide = Assert.Single(new AudioItem(Path.Combine(_dir, "intro.mp3")).BuildSlides(new SlideOptions()));
        Assert.EndsWith("intro.mp3", slide.AudioPath);
        Assert.Equal(slide.AudioPath, slide.MediaPath);
        Assert.Null(slide.VideoPath);
    }

    [Fact]
    public async Task Audio_files_are_embedded_in_saved_schedules()
    {
        var ct = TestContext.Current.CancellationToken;
        var audio = Path.Combine(_dir, "intro.mp3");
        await File.WriteAllBytesAsync(audio, [1, 2, 3, 4], ct);
        var schedule = new Schedule();
        schedule.Items.Add(new AudioItem(audio));
        var path = Path.Combine(_dir, "s.cbschedule");
        await ScheduleFile.SaveAsync(schedule, path, embedMedia: true, ct);
        File.Delete(audio);

        var loaded = await ScheduleFile.LoadAsync(path, Path.Combine(_dir, "media"), ct);
        var item = Assert.IsType<AudioItem>(Assert.Single(loaded.Items));
        Assert.Equal([1, 2, 3, 4], await File.ReadAllBytesAsync(item.Path, ct));
        Assert.Equal("intro.mp3", item.Title);
    }

    [Fact]
    public async Task Embedded_media_keep_their_names()
    {
        var ct = TestContext.Current.CancellationToken;
        var pdf = Path.Combine(_dir, "Sermon slides.pdf");
        var one = Path.Combine(_dir, "one.png");
        var two = Path.Combine(_dir, "two.png");
        foreach (var file in (string[])[pdf, one, two])
        {
            await File.WriteAllBytesAsync(file, [1, 2, 3, (byte)Path.GetFileName(file).Length], ct);
        }

        var schedule = new Schedule();
        schedule.Items.Add(new PresentationItem(pdf));
        schedule.Items.Add(new ImageItem(one));
        schedule.Items.Add(new VideoItem(two));
        schedule.Items.Add(new ImageGroupItem("Photos", [one, two]));
        var path = Path.Combine(_dir, "s.cbschedule");
        await ScheduleFile.SaveAsync(schedule, path, embedMedia: true, ct);

        var loaded = await ScheduleFile.LoadAsync(path, Path.Combine(_dir, "media"), ct);
        Assert.Equal(["Sermon slides.pdf", "one.png", "two.png", "Photos"], loaded.Items.Select(i => i.Title));
        Assert.NotEqual(pdf, loaded.Items.OfType<PresentationItem>().Single().Path); // Really extracted under another name.
        Assert.Equal(["one.png", "two.png"], loaded.Items.OfType<ImageGroupItem>().Single().BuildSlides(new SlideOptions()).Select(s => s.Label));
    }
}
