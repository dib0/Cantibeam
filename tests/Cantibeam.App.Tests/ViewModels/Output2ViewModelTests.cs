using Cantibeam.App.ViewModels;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Themes;

namespace Cantibeam.App.Tests.ViewModels;

/// <summary>Output 2: the live slide with a look of its own.</summary>
public sealed class Output2ViewModelTests
{
    [Fact]
    public Task Output_2_shows_its_own_theme_and_follows_black_and_the_logo_only_when_asked() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        var output2 = vm.Output2;
        var changed = new List<string?>();
        output2.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        h.Vm.InsertItem(new TextItem("Welcome", "Good morning"), 0);
        vm.SelectedScheduleItem = vm.ScheduleItems[0];
        vm.GoLiveCommand.Execute(null);
        Assert.Contains(nameof(Output2ViewModel.Theme), changed);
        Assert.Same(vm.Live.Theme, output2.Theme);

        // Its own theme, while it exists.
        h.Settings.Output2ThemeName = "Lower Third";
        output2.Refresh();
        Assert.Equal("Lower Third", output2.Theme?.Name);
        h.Settings.Output2ThemeName = "Gone";
        Assert.Same(vm.Live.Theme, output2.Theme);

        // Black and the logo apply, as on the projector.
        changed.Clear();
        vm.LiveControl.IsBlack = true;
        Assert.Equal((true, false, false), (output2.IsBlack, output2.HideText, output2.ShowLogo));
        Assert.Contains(nameof(Output2ViewModel.HideText), changed);

        // Or they only hide the text, so a livestream keeps its camera picture.
        h.Settings.Output2FollowsBlack = false;
        Assert.Equal((false, true, false), (output2.IsBlack, output2.HideText, output2.ShowLogo));
        vm.LiveControl.IsBlack = false;
        Assert.False(output2.HideText);
        vm.LiveControl.IsTextHidden = true;
        Assert.True(output2.HideText);
        vm.LiveControl.IsTextHidden = false;
        h.Settings.Output2FollowsBlack = true;
        Assert.False(output2.HideText);
    });
}
