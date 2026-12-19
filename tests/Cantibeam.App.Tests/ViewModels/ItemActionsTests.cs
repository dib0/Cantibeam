using Cantibeam.App.Services;
using Cantibeam.App.ViewModels;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Settings;

namespace Cantibeam.App.Tests.ViewModels;

public class ItemActionsTests
{
    [Fact]
    public Task Going_live_runs_the_actions_of_the_item() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        h.Settings.Signals = ["midi:Lights=note 1"];
        h.Vm.InsertItem(new TextItem("Sermon", "Grace") { Actions = [StreamDeckKey.Parse("signal:lights"), StreamDeckKey.Parse("message:Camera 2"), StreamDeckKey.Parse("stopwatch-restart")] }, 0);
        h.Vm.SelectedScheduleItem = h.Vm.ScheduleItems[0];
        h.Vm.GoLiveCommand.Execute(null);
        await h.Vm.SignalSent;
        Assert.Equal(["Lights"], h.Signals.Sent);
        Assert.Equal("Camera 2", h.Vm.Stage.Message);
        Assert.True(h.Vm.Stage.IsStopwatchRunning);
        Assert.Equal("Signal “Lights” sent.", h.Vm.StatusText);

        // A signal that fails or that is not known here is told; the item is live all the same.
        h.Signals.Problem = "It is off.";
        h.Vm.RunCommand(new RemoteCommand("signal", Text: "Lights"));
        await h.Vm.SignalSent;
        Assert.Equal("It is off.", h.Vm.StatusText);
        h.Vm.RunCommand(new RemoteCommand("signal", Text: "Other"));
        Assert.Contains("“Other” is not set up", h.Vm.StatusText, StringComparison.Ordinal);
        Assert.Equal(2, h.Signals.Sent.Count);
    });

    [Fact]
    public Task The_actions_of_an_item_are_edited_and_undone() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        h.Settings.Signals = ["midi:Lights=note 1", "osc:Cue=h:1 /a"];
        var item = new AudioItem("a.mp3") { Actions = [StreamDeckKey.Parse("signal:Elsewhere")] };
        h.Vm.InsertItem(item, 0);
        h.Vm.SelectedScheduleItem = item;

        await h.Vm.EditItemActionsCommand.ExecuteAsync(null); // Cancel
        Assert.Equal("signal:Elsewhere", Assert.Single(item.Actions).ToString());

        h.Dialogs.ItemActionsEdit = vm =>
        {
            Assert.True(vm.CanEnd);
            Assert.True(vm.HasSignals);
            Assert.Equal("Signal: Elsewhere (not set up here)", vm.Rows[0].Choice.ToString());
            vm.AddCommand.Execute(null);
            vm.Rows[1].Choice = vm.Rows[1].Choices.First(c => c.Action == "message");
            Assert.True(vm.Rows[1].NeedsText);
            vm.Rows[1].Text = "Go";
            vm.AddCommand.Execute(null);
            vm.Rows[2].Choice = vm.Rows[1].Choice; // No text: left out.
            vm.AddCommand.Execute(null);
            vm.RemoveCommand.Execute(vm.Rows[3]);
            vm.Rows[0].Choice = null!;
            vm.ContinueWhenDone = true;
        };
        await h.Vm.EditItemActionsCommand.ExecuteAsync(null);
        Assert.Equal(["signal:Elsewhere", "message:Go"], item.Actions.Select(a => a.ToString()));
        Assert.True(item.ContinueWhenDone);
        h.Vm.Document.Undo();
        Assert.Single(item.Actions);
        Assert.False(item.ContinueWhenDone);
    });

    [Fact]
    public Task An_item_that_ends_goes_on_to_the_next_and_black_stays() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var timed = new TextItem("Notices", "One\n\nTwo") { AdvanceSeconds = 60, ContinueWhenDone = true };
        var countdown = new CountdownItem("Countdown", new CountdownSpec { Duration = TimeSpan.FromSeconds(1) }) { ContinueWhenDone = true };
        var last = new TextItem("Welcome", "Hello") { AdvanceSeconds = 60 };
        h.Vm.InsertItem(timed, 0);
        h.Vm.InsertItem(countdown, 1);
        h.Vm.InsertItem(last, 2);
        h.Vm.SelectedScheduleItem = timed;
        h.Vm.GoLiveCommand.Execute(null);
        while (h.Vm.Live.SelectedIndex < h.Vm.Live.Slides.Count - 1)
        {
            h.Vm.LiveControl.AdvanceSlideshow();
        }

        Assert.Same(timed, h.Vm.Live.Item);
        h.Vm.LiveControl.AdvanceSlideshow();
        Assert.Same(countdown, h.Vm.Live.Item);
        h.Vm.LiveControl.IsBlack = true;
        await UI.WaitFor(() => ReferenceEquals(h.Vm.Live.Item, last), 10000, "the countdown to end");
        Assert.True(h.Vm.LiveControl.IsBlack);

        // Not asked for, and nothing after it: it stays.
        h.Vm.LiveControl.IsBlack = false;
        h.Vm.LiveControl.AdvanceSlideshow();
        last.ContinueWhenDone = true;
        h.Vm.LiveControl.AdvanceSlideshow();
        Assert.Same(last, h.Vm.Live.Item);
    });

    [Fact]
    public Task A_sound_that_ends_goes_on_to_the_next() => UI.Run(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "VLC ships with Cantibeam only on Windows; elsewhere it comes from the system.");
        using var h = await MainHarness.CreateAsync();
        var path = TestFiles.Wav(h.Data.File("short.wav"), TimeSpan.FromSeconds(0.5));
        h.Vm.InsertItem(new AudioItem(path) { ContinueWhenDone = true }, 0);
        h.Vm.InsertItem(new TextItem("Welcome", "Hello"), 1);
        h.Vm.SelectedScheduleItem = h.Vm.ScheduleItems[0];
        h.Vm.GoLiveCommand.Execute(null);
        await UI.WaitFor(() => ReferenceEquals(h.Vm.Live.Item, h.Vm.ScheduleItems[1]), 20000, "the sound to end");
    });
}
