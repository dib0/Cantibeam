using Avalonia.Controls;
using Avalonia.VisualTree;
using Cantibeam.App.Controls;
using Cantibeam.App.Services;
using Cantibeam.App.Tests.Controls;
using Cantibeam.App.Tests.ViewModels;
using Cantibeam.App.Views;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Settings;

namespace Cantibeam.App.Tests.Services;

/// <summary>The parts of NDI output that work without the NDI runtime.</summary>
public sealed class NdiTests
{
    [Fact]
    public void The_newest_installed_runtime_is_tried_first_and_old_ones_are_found_too()
    {
        var installed = new Dictionary<string, string> { ["NDI_RUNTIME_DIR_V3"] = "ndi3", ["NDI_RUNTIME_DIR_V5"] = "ndi5" };
        var candidates = NdiNative.Candidates(installed.GetValueOrDefault).ToList();
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal([Path.Combine("ndi5", "Processing.NDI.Lib.x64.dll"), Path.Combine("ndi3", "Processing.NDI.Lib.x64.dll"), "Processing.NDI.Lib.x64.dll"], candidates);
        }
        else if (OperatingSystem.IsLinux())
        {
            Assert.Equal(["libndi.so.6", "libndi.so.5", "libndi.so.4", "libndi.so.3", "libndi.so.2", "libndi.so"], candidates);
        }
    }

    [Fact]
    public void A_runtime_installed_after_the_starting_program_is_found_in_the_computer_settings()
    {
        var values = new Dictionary<EnvironmentVariableTarget, string> { [EnvironmentVariableTarget.Machine] = "machine" };
        string? Find() => NdiNative.InstalledVariable("NDI_RUNTIME_DIR_V4", (name, target) => name == "NDI_RUNTIME_DIR_V4" ? values.GetValueOrDefault(target) : null);

        Assert.Equal("machine", Find());
        values[EnvironmentVariableTarget.User] = "user";
        Assert.Equal("user", Find());
        values[EnvironmentVariableTarget.Process] = "";
        Assert.Equal("user", Find());
        values[EnvironmentVariableTarget.Process] = "process";
        Assert.Equal("process", Find());
        values.Clear();
        Assert.Null(Find());
    }

    [Fact]
    public void The_settings_say_which_sources_are_sent()
    {
        Assert.Empty(NdiSource.For(new AppSettings()));

        // Beside a projector: one source, the projector's picture or output 2's.
        Assert.Equal([new("Cantibeam", NdiPicture.Projector, true, false)], NdiSource.For(new AppSettings { NdiEnabled = true, NdiTransparent = true, NdiName = " " }));
        Assert.Equal([new("Hall", NdiPicture.Output2, false, false)], NdiSource.For(new AppSettings { NdiEnabled = true, NdiSendsOutput2 = true, NdiName = "Hall" }));

        // In place of every screen; output 2 is the transparent one.
        Assert.Equal(
            [new("Hall", NdiPicture.Projector, false, true), new("Hall Output 2", NdiPicture.Output2, true, true), new("Hall Stage", NdiPicture.Stage, false, true)],
            NdiSource.For(new AppSettings { ProjectorScreen = ScreenMatcher.Ndi, StageScreen = ScreenMatcher.Ndi, Output2Screen = ScreenMatcher.Ndi, NdiTransparent = true, NdiName = "Hall" }));

        // Output 2 that was sent instead of the projector gets a source of its own.
        Assert.Equal([NdiPicture.Projector, NdiPicture.Output2],
            NdiSource.For(new AppSettings { ProjectorScreen = ScreenMatcher.Ndi, NdiEnabled = true, NdiSendsOutput2 = true }).Select(s => s.Picture));
    }

    private sealed class FakeSource(List<string> log, string name) : IDisposable
    {
        public void Dispose() => log.Add("-" + name);
    }

    [Fact]
    public Task A_laptop_without_a_second_screen_projects_over_ndi() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var log = new List<string>();
        var owner = new Window();
        owner.Show();
        var settings = new AppSettings { ProjectorScreen = ScreenMatcher.Ndi, StageScreen = ScreenMatcher.Ndi };
        string? problem = null;
        var host = new ProjectorHost(owner, h.Vm, settings, new Panel())
        {
            StartNdi = source =>
            {
                if (problem is not null)
                {
                    return (null, problem);
                }

                log.Add("+" + source.Name);
                return (new FakeSource(log, source.Name), null);
            },
        };
        h.Vm.AttachProjector(host);

        // The sources are there from the start, and count as the projector; no window opens.
        host.ApplyNdiSettings();
        Assert.Equal(["+Cantibeam", "+Cantibeam Stage"], log);
        Assert.True(h.Vm.IsProjectorOpen);
        Assert.Equal("NDI: Cantibeam, Cantibeam Stage", h.Vm.NdiStatus);
        host.ShowProjector();
        host.ApplyScreenSettings();
        host.OnScreensChanged();
        Assert.Equal(2, log.Count);
        Assert.DoesNotContain(owner.OwnedWindows, w => w is ProjectorWindow);

        // The projector button stops and starts them.
        h.Vm.ToggleProjectorCommand.Execute(null);
        Assert.False(h.Vm.IsProjectorOpen);
        Assert.Equal(string.Empty, h.Vm.NdiStatus);
        host.ApplyScreenSettings();
        Assert.False(h.Vm.IsProjectorOpen);
        h.Vm.ToggleProjectorCommand.Execute(null);
        Assert.True(h.Vm.IsProjectorOpen);

        // Hidden, then another choice in Options: sent again.
        h.Vm.ToggleProjectorCommand.Execute(null);
        settings.StageScreen = ScreenMatcher.None;
        host.ApplyScreenSettings();
        Assert.Equal("NDI: Cantibeam", h.Vm.NdiStatus);

        // Without NDI: not open, and it says why.
        settings.NdiName = "Other";
        problem = "No NDI.";
        host.ApplyScreenSettings();
        Assert.False(h.Vm.IsProjectorOpen);
        Assert.Equal("No NDI.", host.NdiProblem);
        Assert.Equal("No NDI.", h.Vm.StatusText);
        problem = null;
        host.ShowProjector();
        Assert.Null(host.NdiProblem);
        host.CloseAll();
        Assert.Equal("-Other", log[^1]);
        owner.Close();
    });

    [Fact]
    public Task Each_source_shows_what_its_screen_would() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        vm.InsertItem(new TextItem("Welcome", "Good morning"), 0);
        vm.SelectedScheduleItem = vm.ScheduleItems[0];
        vm.GoLiveCommand.Execute(null);
        vm.Stage.MessageDraft = "Last song";
        vm.Stage.SendMessageCommand.Execute(null);
        var size = new Avalonia.Size(1920, 1080);

        foreach (var picture in Enum.GetValues<NdiPicture>())
        {
            var panel = ProjectorWindow.PictureFor(new NdiSource("x", picture, Transparent: picture == NdiPicture.Output2, ReplacesScreen: true), vm, size);
            using var render = new Render(new Viewbox { Child = panel });
            var view = panel.GetVisualDescendants().OfType<SlideView>().First(v => v.Name == "View");
            Assert.Equal(picture == NdiPicture.Stage, view.StageMode);
            Assert.Equal(picture == NdiPicture.Output2, view.IsTransparent);
            Assert.Equal(["Good morning"], view.Slide!.Lines);
            Assert.Empty(panel.GetVisualDescendants().OfType<WebPageView>());
            Assert.Equal(picture == NdiPicture.Stage, panel.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "StageMessage").IsVisible);
            await UI.WaitFor(() => Render.CountNot(render.Capture(), Avalonia.Media.Colors.Black) > 50, what: picture + " to be drawn");
        }

        // Beside a projector, as for a livestream, the live captions stay off.
        var stream = ProjectorWindow.PictureFor(new NdiSource("x", NdiPicture.Projector, false, ReplacesScreen: false), vm, size);
        using var shown = new Render(stream);
        Assert.False(stream.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "CaptionBand").IsVisible);
    });
}
