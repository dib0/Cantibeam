using Cantibeam.Core.Schedules;
using Cantibeam.Core.Settings;
using Cantibeam.Core.Songs;
using Cantibeam.Core.Themes;

namespace Cantibeam.Tests;

public class ServiceCheckTests
{
    private static readonly ScreenInfo Laptop = new("Laptop", 1920, 1080, true);
    private static readonly ScreenInfo Beamer = new("EPSON", 1280, 800, false);

    private static IReadOnlyList<CheckFinding> Check(IReadOnlyList<ScheduleItem> items, AppSettings? settings = null, IReadOnlyList<ScreenInfo>? screens = null,
        string? media = null, bool modified = false, Func<ScheduleItem, Theme?>? theme = null) =>
        ServiceCheck.Run(new ServiceCheckInput
        {
            Items = items,
            Settings = settings ?? new AppSettings(),
            Screens = screens ?? [Laptop, Beamer],
            MainWindowScreen = 0,
            MediaUnavailable = media,
            IsModified = modified,
            ThemeOf = theme,
        });

    [Fact]
    public void A_ready_schedule_with_a_projector_has_no_findings()
    {
        var song = new SongItem(new Song { Title = "Amazing Grace", Lyrics = "Verse 1\nAmazing grace" });
        Assert.Empty(Check([song, new TextItem("Welcome", "Good morning")]));
    }

    [Fact]
    public void An_empty_or_unsaved_schedule_is_a_warning()
    {
        var empty = Assert.Single(Check([]));
        Assert.Equal(CheckLevel.Warning, empty.Level);
        Assert.Equal("The schedule is empty.", empty.Message);

        var unsaved = Assert.Single(Check([new TextItem("Welcome", "Hi")], modified: true));
        Assert.Equal("The schedule has changes that are not saved.", unsaved.Message);

        // An empty schedule that is "modified" is not unsaved work.
        Assert.Single(Check([], modified: true));
    }

    [Fact]
    public void The_projector_screen_is_checked()
    {
        var items = new ScheduleItem[] { new TextItem("Welcome", "Hi") };

        var alone = Assert.Single(Check(items, screens: [Laptop]));
        Assert.Equal(CheckLevel.Error, alone.Level);
        Assert.StartsWith("No projector is connected", alone.Message, StringComparison.Ordinal);

        // Two screens, but the main window is on the only one that is not primary.
        var taken = ServiceCheck.Run(new ServiceCheckInput { Items = items, Settings = new AppSettings(), Screens = [Laptop, Beamer], MainWindowScreen = 1 });
        Assert.StartsWith("No screen is free", Assert.Single(taken).Message, StringComparison.Ordinal);

        var none = new AppSettings { ProjectorScreen = -2 };
        Assert.Equal(CheckLevel.Warning, Assert.Single(Check(items, none)).Level);
        Assert.Empty(Check(items, new AppSettings { ProjectorScreen = -2, NdiEnabled = true }));

        // Over NDI no second screen is needed, but NDI must work, and a web page cannot be sent.
        var ndi = new AppSettings { ProjectorScreen = ScreenMatcher.Ndi };
        Assert.Null(ScreenMatcher.ForProjector([Laptop, Beamer], ndi, 0));
        Assert.Empty(Check(items, ndi, [Laptop]));
        var broken = ServiceCheck.Run(new ServiceCheckInput { Items = items, Settings = ndi, Screens = [Laptop], NdiProblem = "No NDI." });
        Assert.Equal((CheckLevel.Error, "No NDI."), (Assert.Single(broken).Level, broken[0].Message));
        Assert.Equal("Site: a web page can only be shown on a projector screen, not over NDI.", Assert.Single(Check([new WebItem("Site", "https://example.org")], ndi)).Message);
        Assert.Empty(Check([new WebItem("Site", "https://example.org")]));

        // A chosen screen that is gone: the projector would open elsewhere.
        var gone = new AppSettings { ProjectorScreen = 1, ProjectorScreenKey = "BenQ|1920x1080" };
        var elsewhere = Assert.Single(Check(items, gone, [Laptop, Beamer, new ScreenInfo(null, 1024, 768, false)]));
        Assert.Equal(CheckLevel.Warning, elsewhere.Level);
        Assert.Equal("The chosen projector screen is not connected; the projector would open on EPSON (1280 x 800).", elsewhere.Message);
        Assert.Empty(Check(items, new AppSettings { ProjectorScreen = 1, ProjectorScreenKey = Beamer.Key }));

        var stage = new AppSettings { StageScreen = 2, StageScreenKey = "Stage|1920x1080" };
        Assert.Equal("The stage view screen is not connected, so the stage view will not open.", Assert.Single(Check(items, stage)).Message);
        var output2 = new AppSettings { Output2Screen = 2, Output2ScreenKey = "Hall TV|1920x1080" };
        Assert.Equal("The screen for output 2 is not connected, so output 2 will not open.", Assert.Single(Check(items, output2)).Message);
    }

    [Fact]
    public void Items_with_missing_files_failures_or_nothing_to_show_are_listed_errors_first()
    {
        var dir = Directory.CreateTempSubdirectory("cantibeam-check-").FullName;
        try
        {
            var picture = Path.Combine(dir, "welcome.png");
            File.WriteAllBytes(picture, [1, 2, 3]);
            var empty = new SongItem(new Song { Title = "Empty", Lyrics = string.Empty });
            var missing = new ImageItem(Path.Combine(dir, "gone.png"));
            var failed = new PresentationItem(Path.Combine(dir, "talk.pdf")) { Problem = "The presentation could not be opened." };
            File.WriteAllBytes(failed.Path, [1]);
            var video = new VideoItem(picture);

            var findings = Check([empty, missing, failed, video, new ImageItem(picture)], media: "VLC is missing.");
            Assert.Equal(
                [
                    $"{missing.Title}: the file gone.png was not found.",
                    $"{failed.Title}: The presentation could not be opened.",
                    $"{video.Title}: VLC is missing.",
                    "Empty: has nothing to show.",
                ],
                findings.Select(f => f.Message));
            Assert.Equal([CheckLevel.Error, CheckLevel.Error, CheckLevel.Error, CheckLevel.Warning], findings.Select(f => f.Level));
            Assert.Same(missing, findings[0].Item);
            Assert.Same(empty, findings[3].Item);

            // Video that can play is fine.
            Assert.Empty(Check([video]));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void A_missing_theme_background_is_named_once()
    {
        var theme = new Theme { Name = "Sunrise", BackgroundKind = BackgroundKind.Image, BackgroundPath = Path.Combine(Path.GetTempPath(), "no-such-sunrise.jpg") };
        var a = new TextItem("A", "First text");
        var b = new TextItem("B", "Second text");
        var finding = Assert.Single(Check([a, b], theme: _ => theme));
        Assert.Equal(CheckLevel.Warning, finding.Level);
        Assert.Equal("The background of the theme Sunrise was not found: no-such-sunrise.jpg. A black background is shown instead.", finding.Message);
        Assert.Same(a, finding.Item);

        Assert.Empty(Check([a], theme: _ => new Theme { BackgroundKind = BackgroundKind.Color }));
        Assert.Throws<ArgumentNullException>(() => ServiceCheck.Run(null!));
    }
}
