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
