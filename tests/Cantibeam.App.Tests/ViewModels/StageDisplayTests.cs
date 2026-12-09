using Avalonia.Controls;
using Cantibeam.App.ViewModels;
using Cantibeam.App.Views;
using Cantibeam.Core.Schedules;

namespace Cantibeam.App.Tests.ViewModels;

public class StageDisplayTests
{
    [Fact]
    public void Durations_read_as_minutes_and_seconds_then_hours()
    {
        Assert.Equal("0:00", StageDisplay.Duration(TimeSpan.FromSeconds(-3)));
        Assert.Equal("0:05", StageDisplay.Duration(TimeSpan.FromSeconds(5)));
        Assert.Equal("12:34", StageDisplay.Duration(new TimeSpan(0, 12, 34)));
        Assert.Equal("1:02:03", StageDisplay.Duration(new TimeSpan(1, 2, 3)));
    }

    [Fact]
    public Task The_clock_and_timers_follow_the_live_item_and_the_service() => UI.Run(() =>
    {
        var now = DateTimeOffset.Now; // the live item counts from the real clock
        using var live = new LiveController();
        using var stage = new StageDisplay(live, () => now);
        Assert.Equal(now.ToString("HH:mm", System.Globalization.CultureInfo.CurrentCulture), stage.Clock);
        Assert.Equal(string.Empty, stage.ItemTime);
        Assert.Equal(string.Empty, stage.ServiceTime);
        Assert.Null(stage.ServiceStartedAt);
        Assert.Equal("The service timer starts when the first item goes live.", stage.ServiceTimerText);
        Assert.False(stage.ResetServiceTimerCommand.CanExecute(null));

        var welcome = new TextItem("Welcome", "Good morning");
        live.Show(welcome, welcome.BuildSlides(new SlideOptions()), null, 0);
        Assert.Equal(now, stage.ServiceStartedAt);
        now = now.AddMinutes(3).AddSeconds(7);
        stage.Tick();
        Assert.Equal(now.ToString("HH:mm", System.Globalization.CultureInfo.CurrentCulture), stage.Clock);
        Assert.Equal("3:07", stage.ServiceTime);
        Assert.Equal("3:07", stage.ItemTime);
        Assert.Equal("Service timer: 3:07", stage.ServiceTimerText);

        // Another item: its own time starts again, the service goes on.
        var next = new TextItem("Notices", "Coffee after");
        live.Show(next, next.BuildSlides(new SlideOptions()), null, 0);
        now = now.AddHours(1);
        stage.Tick();
        Assert.Equal("1:03:07", stage.ServiceTime);

        stage.ResetServiceTimerCommand.Execute(null);
        Assert.Equal("0:00", stage.ServiceTime);
        live.Clear(remember: false);
        stage.Tick();
        Assert.Equal(string.Empty, stage.ItemTime);
        stage.ResetServiceTimerCommand.Execute(null); // nothing live: waits for the next item
        Assert.Null(stage.ServiceStartedAt);
        Assert.Equal(string.Empty, stage.ServiceTime);
    });

    [Fact]
    public Task Messages_are_sent_and_taken_off() => UI.Run(() =>
    {
        using var live = new LiveController();
        using var stage = new StageDisplay(live);
        Assert.False(stage.SendMessageCommand.CanExecute(null));
        Assert.False(stage.ClearMessageCommand.CanExecute(null));
        stage.MessageDraft = "  One more chorus ";
        stage.SendMessageCommand.Execute(null);
        Assert.Equal("One more chorus", stage.Message);
        Assert.True(stage.HasMessage);
        Assert.Equal("On stage now: One more chorus", stage.MessageNow);
        stage.ClearMessageCommand.Execute(null);
        Assert.False(stage.HasMessage);
        Assert.Equal(string.Empty, stage.MessageNow);
        stage.Start();
        stage.Start();
    });

    [Fact]
    public Task The_stage_window_shows_the_bar_and_the_message_and_the_projector_does_not() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        var stageWindow = new ProjectorWindow(stage: true) { DataContext = vm, Width = 1280, Height = 720 };
        var projector = new ProjectorWindow(stage: false) { DataContext = vm, Width = 1280, Height = 720 };
        stageWindow.Show();
        projector.Show();
        try
        {
            UI.Pump();
            Assert.True(stageWindow.IsStage);
            Assert.False(projector.IsStage);
            Assert.True(Find.Named<Grid>(stageWindow, "StageBar").IsVisible);
            Assert.False(Find.Named<Grid>(projector, "StageBar").IsVisible);
            var banner = Find.Named<Border>(stageWindow, "StageMessage");
            Assert.False(banner.IsVisible);

            vm.Stage.MessageDraft = "Last song";
            vm.Stage.SendMessageCommand.Execute(null);
            UI.Pump();
            Assert.True(banner.IsVisible);
            Assert.Equal("Last song", Find.Named<TextBlock>(stageWindow, "StageMessageText").Text);
            Assert.False(Find.Named<Border>(projector, "StageMessage").IsVisible);

            // The text grows with the screen.
            stageWindow.Height = 1080;
            UI.Pump();
            await UI.WaitFor(() => Find.Named<TextBlock>(stageWindow, "StageMessageText").FontSize > 60, 3000, "the stage text to grow");
            Assert.True(Find.Named<TextBlock>(stageWindow, "StageClock").FontSize > 40);

            // Turned off in Options.
            h.Settings.StageShowClock = false;
            h.Settings.StageShowTimers = false;
            Assert.False(vm.StageShowClock);
            Assert.False(vm.StageShowTimers);
        }
        finally
        {
            stageWindow.Close();
            projector.Close();
        }
    });
}
