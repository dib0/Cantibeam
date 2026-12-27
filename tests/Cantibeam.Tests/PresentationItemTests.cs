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

    [Theory]
    [InlineData("1-3, 5", "1-3, 5")]
    [InlineData("5;1,2", "5, 1, 2")]
    [InlineData("300 - 302", "300-302")]
    [InlineData("3, 3, 4, 5, 6", "3-6")]
    [InlineData("", null)]
    [InlineData("first", null)]
    [InlineData("4-2", null)]
    [InlineData("2001", null)]
    public void Slide_numbers_are_read_as_people_write_them(string text, string? expected) =>
        Assert.Equal(expected, SlideSelection.Parse(text) is { } slides ? SlideSelection.Format(slides) : null);

    [Fact]
    public void Only_the_chosen_slides_are_shown_with_all_their_steps()
    {
        var item = new PresentationItem(Path.Combine(_dir, "news.pptx")) { Pages = ["001.png", "002-1.png", "002-2.png", "004.png"] };
        Assert.Equal([1, 2, 4], item.AllSlides);
        Assert.Equal("news.pptx", item.Title);
        item.SlideNumbers = "4, 2";
        Assert.Equal("news.pptx (slides 4, 2)", item.Title);
        Assert.Equal(["Slide 4", "Slide 2.1", "Slide 2.2"], item.BuildSlides(new SlideOptions()).Select(s => s.Label));
        Assert.Equal([4, 2, 2], item.BuildSlides(new SlideOptions()).Select(s => s.Number));

        // The file was replaced by a shorter one.
        item.SlideNumbers = "9";
        Assert.Equal("The file has none of the chosen slides.", Assert.Single(item.BuildSlides(new SlideOptions())).Lines[^1]);
        item.SlideNumbers = "nonsense";
        Assert.Null(item.SlideNumbers);
    }

    [Fact]
    public async Task The_chosen_slides_are_kept_in_the_schedule_file_and_in_a_copy()
    {
        var ct = TestContext.Current.CancellationToken;
        var source = Path.Combine(_dir, "news.pdf");
        await File.WriteAllTextAsync(source, "%PDF-1.4", ct);
        var schedule = new Schedule();
        var item = new PresentationItem(source) { SlideNumbers = "2-4", AdvanceSeconds = 7, ThemeName = "Plain" };
        schedule.Items.Add(item);
        var copy = Assert.IsType<PresentationItem>(ScheduleItemTypes.Copy(item));
        Assert.NotEqual(item.Id, copy.Id);
        Assert.Equal((source, "news.pdf", "2-4", 7, "Plain"), (copy.Path, copy.FileName, copy.SlideNumbers, copy.AdvanceSeconds, copy.ThemeName));
        copy.SlideNumbers = null;
        schedule.Items.Add(copy);
        var path = Path.Combine(_dir, "s.cbschedule");
        await ScheduleFile.SaveAsync(schedule, path, embedMedia: true, ct);
        var loaded = (await ScheduleFile.LoadAsync(path, Path.Combine(_dir, "media"), ct)).Items.Cast<PresentationItem>().ToList();
        Assert.Equal(["2-4", null], loaded.Select(i => i.SlideNumbers));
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

    [Fact]
    public async Task A_name_of_its_own_replaces_the_file_name_and_is_kept_in_the_schedule_file()
    {
        var ct = TestContext.Current.CancellationToken;
        var source = Path.Combine(_dir, "2026-12-27 v3 final.pptx");
        await File.WriteAllTextAsync(source, "x", ct);
        var item = new PresentationItem(source) { SlideNumbers = "2-4" };
        Assert.Equal(("2026-12-27 v3 final.pptx", (string?)null, "2026-12-27 v3 final.pptx (slides 2-4)"), (item.Name, item.OwnName, item.Title));

        var changed = new List<string?>();
        item.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        item.Name = "  Sermon  ";
        Assert.Equal(("Sermon", "Sermon", "Sermon"), (item.Name, item.OwnName, item.Title));
        Assert.Equal(["Name", "Title"], changed);

        // The same goes for the other items that are named after their file.
        var picture = new ImageItem(Path.Combine(_dir, "IMG_0412.jpg")) { Name = "Welcome" };
        var video = new VideoItem(Path.Combine(_dir, "clip.mp4")) { Name = "Mission film" };
        var audio = new AudioItem(Path.Combine(_dir, "track 7.mp3")) { Name = "Music before the service" };
        Assert.Equal(["Welcome", "Mission film", "Music before the service"], [picture.Title, video.Title, audio.Title]);
        Assert.Equal("Welcome", Assert.Single(picture.BuildSlides(new SlideOptions())).Label);

        // A copy and the schedule file keep the name, next to the name of the file.
        var copy = Assert.IsType<PresentationItem>(ScheduleItemTypes.Copy(item));
        Assert.Equal(("Sermon", "2026-12-27 v3 final.pptx"), (copy.Title, copy.FileName));
        var schedule = new Schedule();
        schedule.Items.Add(item);
        schedule.Items.Add(new PresentationItem(source));
        var path = Path.Combine(_dir, "named.cbschedule");
        await ScheduleFile.SaveAsync(schedule, path, embedMedia: true, ct);
        var loaded = (await ScheduleFile.LoadAsync(path, Path.Combine(_dir, "media"), ct)).Items.Cast<PresentationItem>().ToList();
        Assert.Equal(["Sermon", "2026-12-27 v3 final.pptx"], loaded.Select(i => i.Title));
        Assert.Equal(["Sermon", null], loaded.Select(i => i.OwnName));
        Assert.Equal(["Welcome", "Mission film", "Music before the service"],
            new ScheduleItem[] { picture, video, audio }.Select(i => ScheduleItemTypes.Copy(i)!.Title));

        // An empty name, or the file's own, gives the file's name back.
        item.Name = " ";
        Assert.Equal((null, "2026-12-27 v3 final.pptx (slides 2-4)"), (item.OwnName, item.Title));
        item.Name = "2026-12-27 v3 final.pptx";
        Assert.Null(item.OwnName);
    }

    [Fact]
    public async Task Slides_get_names_of_their_own_which_the_schedule_file_and_a_copy_keep()
    {
        var ct = TestContext.Current.CancellationToken;
        var source = Path.Combine(_dir, "service.pptx");
        await File.WriteAllTextAsync(source, "x", ct);
        var item = new PresentationItem(source) { Pages = ["001.png", "002-1.png", "002-2.png", "003.png"] };
        Assert.Equal(("Slide 2", "Slide 3"), (item.SlideName(2), PresentationItem.NumberName(3)));

        item.SlideNames = item.WithSlideName(1, "  Welcome ");
        item.SlideNames = item.WithSlideName(2, "Notices");
        Assert.Equal(["Welcome", "Notices (1)", "Notices (2)", "Slide 3"], item.BuildSlides(new SlideOptions()).Select(s => s.Label));
        Assert.Equal("Welcome", item.SlideName(1));

        // The name belongs to the slide of the file, whichever slides are shown.
        item.SlideNumbers = "3, 1";
        Assert.Equal(["Slide 3", "Welcome"], item.BuildSlides(new SlideOptions()).Select(s => s.Label));
        item.SlideNumbers = null;

        // A copy and the schedule file keep the names.
        var copy = Assert.IsType<PresentationItem>(ScheduleItemTypes.Copy(item));
        Assert.Equal([(1, "Welcome"), (2, "Notices")], copy.SlideNames.OrderBy(n => n.Key).Select(n => (n.Key, n.Value)));
        var schedule = new Schedule();
        schedule.Items.Add(item);
        schedule.Items.Add(new PresentationItem(source));
        var path = Path.Combine(_dir, "slides.cbschedule");
        await ScheduleFile.SaveAsync(schedule, path, embedMedia: true, ct);
        var loaded = (await ScheduleFile.LoadAsync(path, Path.Combine(_dir, "media"), ct)).Items.Cast<PresentationItem>().ToList();
        Assert.Equal(["Notices", "Welcome"], loaded[0].SlideNames.Values.Order());
        Assert.Empty(loaded[1].SlideNames);

        // An empty name, or the one the slide has by its number, gives the number back.
        Assert.Equal([2], item.WithSlideName(1, " ").Keys);
        Assert.Equal([1], item.WithSlideName(2, "Slide 2").Keys);
        Assert.Equal([1, 2], item.WithSlideName(0, "Nothing").Keys.Order());

        // Names that make no sense are left out, and a very long one is cut.
        item.SlideNames = new Dictionary<int, string> { [0] = "No slide", [3] = "  ", [4] = new string('x', 300) };
        Assert.Equal((4, PresentationItem.MaxSlideNameLength), (Assert.Single(item.SlideNames).Key, item.SlideNames[4].Length));
        Assert.Throws<ArgumentNullException>(() => item.SlideNames = null!);
    }
}
