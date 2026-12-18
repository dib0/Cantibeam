using Cantibeam.App.Services;
using Cantibeam.Core.Schedules;

namespace Cantibeam.App.Tests.ViewModels;

/// <summary>The health light as the main window gathers it.</summary>
public sealed class MainWindowViewModelHealthTests
{
    [Fact]
    public Task The_light_follows_the_projector_and_the_servers() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        vm.AdjustHealthInputs = i => i with { FreeDiskBytes = 50L * 1024 * 1024 * 1024, MemoryLoad = 0.3 };
        vm.RefreshHealth();
        Assert.Equal(HealthLevel.Good, vm.Health);
        Assert.False(vm.IsHealthWarning || vm.IsHealthProblem);
        Assert.Equal(6, vm.HealthChecks.Count);
        Assert.StartsWith("All is well", vm.HealthSummary, StringComparison.Ordinal);

        // Live without the projector window: red, and the mouse-over says why.
        vm.InsertItem(new TextItem("Welcome", "Good morning"), 0);
        vm.SelectedScheduleItem = vm.ScheduleItems[0];
        vm.GoLiveCommand.Execute(null);
        h.Projector.HideProjector();
        vm.RefreshHealth();
        Assert.True(vm.IsHealthProblem);
        Assert.Equal("Needs attention now: Something is live, but the projector window is closed. Click for details.", vm.HealthSummary);

        // The projector shown on the only screen: orange.
        h.Projector.ShowProjector();
        h.Projector.Screens = [new("Laptop", 1920, 1080, true)];
        vm.RefreshHealth();
        Assert.True(vm.IsHealthWarning);
        Assert.Equal("Only one screen is connected: check the projector's cable and power.", vm.HealthChecks[0].Message);

        // The lyrics page turned on but not running.
        h.Projector.Screens = [new("Laptop", 1920, 1080, true), new("Projector", 1280, 800, false)];
        h.Settings.RemoteEnabled = true;
        vm.RefreshHealth();
        Assert.Equal(HealthLevel.Problem, vm.HealthChecks.Single(c => c.Name == "Servers").Level);

        // A standby adds a line, and the list shrinks again without it.
        h.Settings.RemoteEnabled = false;
        h.Settings.StandbyEnabled = true;
        h.Settings.StandbyAddress = "http://127.0.0.1:9";
        h.Settings.StandbyTokenValue = "a-control-token-of-enough-length";
        await vm.ApplyStandbySettingsAsync();
        vm.RefreshHealth();
        Assert.Equal(7, vm.HealthChecks.Count);
        Assert.Equal("Standby", vm.HealthChecks[^1].Name);
        h.Settings.StandbyEnabled = false;
        await vm.ApplyStandbySettingsAsync();
        vm.RefreshHealth();
        Assert.Equal(6, vm.HealthChecks.Count);
        Assert.Equal(HealthLevel.Good, vm.Health);

        // Without adjustments the computer's own disk and memory are read.
        vm.AdjustHealthInputs = null;
        vm.RefreshHealth();
        Assert.NotEqual("Unknown.", vm.HealthChecks.Single(c => c.Name == "Disk space").Message);
    });
}
