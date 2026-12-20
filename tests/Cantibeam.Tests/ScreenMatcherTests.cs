using Cantibeam.Core.Settings;

namespace Cantibeam.Tests;

public sealed class ScreenMatcherTests
{
    private static readonly ScreenInfo Laptop = new("Built-in display", 1920, 1080, true);
    private static readonly ScreenInfo Projector = new("EPSON PJ", 1280, 800, false);
    private static readonly ScreenInfo Monitor = new("DELL P2419H", 1920, 1080, false);

    [Fact]
    public void A_screen_is_found_by_name_and_size_wherever_it_is_listed()
    {
        Assert.Equal("EPSON PJ|1280x800", Projector.Key);
        Assert.Equal("?|800x600", new ScreenInfo(" ", 800, 600, false).Key);
        Assert.Equal(2, ScreenMatcher.Find([Laptop, Monitor, Projector], Projector.Key, 1));
        Assert.Equal(1, ScreenMatcher.Find([Laptop, Projector], Projector.Key, 2));

        // The same monitor at another resolution.
        Assert.Equal(1, ScreenMatcher.Find([Laptop, Projector with { Width = 1920, Height = 1200 }], Projector.Key, 5));

        // Not connected: nothing, rather than whatever screen now has that number.
        Assert.Null(ScreenMatcher.Find([Laptop, Monitor], Projector.Key, 1));
        Assert.Null(ScreenMatcher.Find([Laptop, new ScreenInfo(null, 1280, 720, false)], "?|1280x800", 1));

        // Two screens of the same model are told apart by size only; otherwise the first.
        Assert.Null(ScreenMatcher.Find([Monitor with { Width = 2560 }, Monitor with { Width = 3840 }], Monitor.Key, 0));

        // Settings from before keys: the number.
        Assert.Equal(1, ScreenMatcher.Find([Laptop, Monitor], null, 1));
        Assert.Null(ScreenMatcher.Find([Laptop], null, 3));
        Assert.Null(ScreenMatcher.Find([Laptop], null, -1));
    }

    [Fact]
    public void Only_a_chosen_screen_is_kept_free_for_an_output()
    {
        ScreenInfo[] screens = [Laptop, Monitor, Projector];
        var settings = new AppSettings { ProjectorScreen = 2, ProjectorScreenKey = Projector.Key, StageScreen = 1, StageScreenKey = Monitor.Key };
        Assert.Equal([false, true, true], Enumerable.Range(0, 3).Select(i => ScreenMatcher.IsOutput(screens, settings, i)));
        Assert.Equal([false, false, false], Enumerable.Range(0, 3).Select(i => ScreenMatcher.IsOutput(screens, new AppSettings(), i)));
    }

    [Fact]
    public void The_projector_goes_to_its_screen_or_a_spare_one_never_the_stage_screen()
    {
        var settings = new AppSettings { ProjectorScreen = 2, ProjectorScreenKey = Projector.Key, StageScreen = 1, StageScreenKey = Monitor.Key };
        Assert.Equal(2, ScreenMatcher.ForProjector([Laptop, Monitor, Projector], settings, 0));
        Assert.Equal(1, ScreenMatcher.ForStage([Laptop, Monitor, Projector], settings));

        // Projector not plugged in: not onto the stage monitor, not onto the main window's screen.
        Assert.Null(ScreenMatcher.ForProjector([Laptop, Monitor], settings, 0));
        Assert.Equal(2, ScreenMatcher.ForProjector([Laptop, Monitor, new ScreenInfo("Other", 1024, 768, false)], settings, 0));

        // Automatic and None.
        Assert.Equal(1, ScreenMatcher.ForProjector([Laptop, Projector], new AppSettings(), 0));
        Assert.Null(ScreenMatcher.ForProjector([Laptop, Projector], new AppSettings(), 1));
        Assert.Null(ScreenMatcher.ForProjector([Laptop, Projector], new AppSettings { ProjectorScreen = -2 }, 0));
        Assert.Null(ScreenMatcher.ForStage([Laptop, Projector], new AppSettings()));
    }

    [Fact]
    public void Output_2_has_its_own_screen_which_the_projector_leaves_free()
    {
        var settings = new AppSettings { Output2Screen = 1, Output2ScreenKey = Monitor.Key };
        Assert.Equal(1, ScreenMatcher.ForOutput2([Laptop, Monitor, Projector], settings));
        Assert.Equal(2, ScreenMatcher.ForProjector([Laptop, Monitor, Projector], settings, 0));
        Assert.Null(ScreenMatcher.ForOutput2([Laptop, Projector], settings));
        Assert.Null(ScreenMatcher.ForOutput2([Laptop, Monitor], new AppSettings()));
    }
}
