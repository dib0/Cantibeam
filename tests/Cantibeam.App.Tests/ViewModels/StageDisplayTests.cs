using Avalonia.Controls;
using Cantibeam.App.ViewModels;
using Cantibeam.App.Views;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Settings;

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

    [Fact]
    public Task The_stopwatch_counts_up_pauses_and_resets() => UI.Run(() =>
    {
        var now = DateTimeOffset.Now;
        using var live = new LiveController();
        using var stage = new StageDisplay(live, () => now);
        Assert.Equal("0:00", stage.Stopwatch);
        Assert.False(stage.HasStopwatch);
        Assert.False(stage.ResetStopwatchCommand.CanExecute(null));
        Assert.Equal("Stopwatch: 0:00", stage.StopwatchText);
        Assert.Contains("{stopwatch}", StageDisplay.FieldsHint, StringComparison.Ordinal);

        stage.ToggleStopwatchCommand.Execute(null);
        Assert.True(stage.IsStopwatchRunning);
        now = now.AddSeconds(75);
        stage.Tick();
        Assert.Equal("1:15", stage.Stopwatch);
        Assert.Equal("1:15", stage.FieldValue(SlideFields.Stopwatch));

        // Paused, the time stands still; started again it goes on from there.
        stage.ToggleStopwatchCommand.Execute(null);
        now = now.AddSeconds(30);
        stage.Tick();
        Assert.Equal("1:15", stage.Stopwatch);
        Assert.True(stage.HasStopwatch);
        stage.ToggleStopwatchCommand.Execute(null);
        now = now.AddSeconds(5);
        stage.Tick();
        Assert.Equal("1:20", stage.Stopwatch);

        // Reset while running: counts on from zero.
        stage.ResetStopwatchCommand.Execute(null);
        Assert.Equal("0:00", stage.Stopwatch);
        now = now.AddSeconds(3);
        Assert.Equal("0:03", stage.FieldValue(SlideFields.Stopwatch));
        stage.ToggleStopwatchCommand.Execute(null);
        stage.ResetStopwatchCommand.Execute(null);
        Assert.False(stage.HasStopwatch);

        Assert.Equal(now.ToString("HH:mm", System.Globalization.CultureInfo.CurrentCulture), stage.FieldValue(SlideFields.Clock));
        Assert.Equal("0:00", stage.FieldValue(SlideFields.Item));
        Assert.Equal("0:00", stage.FieldValue(SlideFields.Service));
        Assert.Null(stage.FieldValue("{other}"));
    });

    [Fact]
    public Task Slide_text_shows_live_times_and_the_stopwatch_is_on_the_remote_and_the_deck() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        vm.InsertItem(new TextItem("Timer", "Sermon {item}" + Environment.NewLine + "Now {clock}"), 0);
        var projector = new ProjectorWindow(stage: true) { DataContext = vm, Width = 640, Height = 360 };
        projector.Show();
        try
        {
            vm.RunCommand(new Cantibeam.App.Services.RemoteCommand("item", 0));
            UI.Pump();
            var view = Find.Named<Cantibeam.App.Controls.SlideView>(projector, "View");
            Assert.Same(vm.Stage, view.FieldSource);
            Assert.Equal("0:00", view.FieldValue(SlideFields.Item));
            Assert.Equal("0:00", new Cantibeam.App.Controls.SlideView().FieldValue(SlideFields.Stopwatch));
            Assert.Equal("0:00", new Cantibeam.App.Controls.SlideView { TimerStart = DateTime.Now }.FieldValue(SlideFields.Item));
            Assert.NotNull(new Cantibeam.App.Controls.SlideView().FieldValue(SlideFields.Clock));
            Assert.Null(new Cantibeam.App.Controls.SlideView().FieldValue("{x}"));
            var frame = Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(projector)!;
            Assert.True(Cantibeam.App.Tests.Controls.Render.CountNot(frame, Avalonia.Media.Colors.Black) > 50);

            vm.RunCommand(new Cantibeam.App.Services.RemoteCommand("stopwatch"));
            Assert.True(vm.Stage.IsStopwatchRunning);
            UI.Pump();
            Assert.True(Find.Named<TextBlock>(projector, "StageStopwatch").IsVisible);
            vm.RunCommand(new Cantibeam.App.Services.RemoteCommand("stopwatch"));
            vm.RunCommand(new Cantibeam.App.Services.RemoteCommand("stopwatch-reset"));
            Assert.False(vm.Stage.HasStopwatch);
            Assert.Contains("stopwatch-reset", StreamDeckLayout.Actions);
        }
        finally
        {
            projector.Close();
        }
    });

    [Fact]
    public Task Chords_move_up_and_down_for_the_band_without_changing_the_song() => UI.Run(async () =>
    {
        using var live = new LiveController();
        using var stage = new StageDisplay(live, () => DateTimeOffset.Now);
        Assert.Equal(("Chords as written", false), (stage.TransposeText, stage.ResetTransposeCommand.CanExecute(null)));
        Assert.Equal("G  C", stage.TransposeChords("G  C"));
        stage.TransposeUpCommand.Execute(null);
        stage.TransposeUpCommand.Execute(null);
        Assert.Equal(("Chords moved +2 semitones", true), (stage.TransposeText, stage.ResetTransposeCommand.CanExecute(null)));
        Assert.Equal("A  D", stage.TransposeChords("G  C"));
        for (var i = 0; i < 10; i++)
        {
            stage.TransposeUpCommand.Execute(null);
        }

        Assert.Equal(0, stage.Transpose); // twelve up is the same key
        stage.TransposeDownCommand.Execute(null);
        Assert.Equal("Chords moved -1 semitones", stage.TransposeText);
        stage.ResetTransposeCommand.Execute(null);
        Assert.False(stage.IsTransposed);

        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        vm.InsertItem(new SongItem(new Core.Songs.Song { Title = "Grace", Lyrics = "Verse 1\nG      C\nAmazing grace" }), 0);
        h.Settings.StreamDeckKeys = ["transpose-up", "transpose-down", "transpose-reset"];
        h.Settings.StreamDeckEnabled = true;
        h.StreamDecks.Plugged.Enqueue(new Cantibeam.App.Tests.FakeStreamDeck());
        var deck = h.Composition.Get<Cantibeam.App.Services.StreamDeck.StreamDeckController>();
        deck.Apply();
        var projector = new ProjectorWindow(stage: true) { DataContext = vm, Width = 640, Height = 360 };
        projector.Show();
        try
        {
            vm.RunCommand(new Cantibeam.App.Services.RemoteCommand("item", 0));
            vm.RunCommand(new Cantibeam.App.Services.RemoteCommand("transpose-up"));
            vm.RunCommand(new Cantibeam.App.Services.RemoteCommand("transpose-up"));
            vm.RunCommand(new Cantibeam.App.Services.RemoteCommand("transpose-down"));
            UI.Pump();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, Find.Named<Cantibeam.App.Controls.SlideView>(projector, "View").ChordTranspose);
            Assert.Equal(["G#     C#"], vm.Live.Slides[0].ChordLines.Select(vm.Stage.TransposeChords));
            Assert.Equal("G      C", vm.Live.Slides[0].ChordLines[0]); // the song keeps its chords
            Assert.Equal(("Chords up", Cantibeam.App.Services.StreamDeck.StreamDeckTone.Warning), (deck.Faces[0].Label, deck.Faces[0].Tone));
            Assert.Equal("+1", deck.Faces[2].Big);
            vm.RunCommand(new Cantibeam.App.Services.RemoteCommand("transpose-reset"));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(Cantibeam.App.Services.StreamDeck.StreamDeckTone.Dim, deck.Faces[2].Tone);
            Assert.Contains("transpose-reset", StreamDeckLayout.Actions);
            Assert.Contains(StreamDeckActionChoice.All, a => a.Action == "transpose-down" && a.Label == "Chords a semitone down");
        }
        finally
        {
            projector.Close();
        }
    });

    [Fact]
    public Task Background_and_notices_can_be_hidden_one_by_one() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        vm.InsertItem(new TextItem("Notices", "Coffee"), 0);
        var projector = new ProjectorWindow(stage: false) { DataContext = vm, Width = 640, Height = 360 };
        var stageWindow = new ProjectorWindow(stage: true) { DataContext = vm, Width = 640, Height = 360 };
        projector.Show();
        stageWindow.Show();
        try
        {
            UI.Pump();
            var notices = Find.Named<Cantibeam.App.Controls.NoticeOverlay>(projector, "Notices");
            var view = Find.Named<Cantibeam.App.Controls.SlideView>(projector, "View");
            Assert.True(notices.IsVisible);
            Assert.False(view.HideBackground);

            vm.ToggleHideNoticesCommand.Execute(null);
            vm.ToggleHideBackgroundCommand.Execute(null);
            UI.Pump();
            Assert.False(notices.IsVisible);
            Assert.True(view.HideBackground);
            Assert.False(Find.Named<Cantibeam.App.Controls.NoticeOverlay>(stageWindow, "Notices").IsVisible);

            vm.RunCommand(new Cantibeam.App.Services.RemoteCommand("notices"));
            vm.RunCommand(new Cantibeam.App.Services.RemoteCommand("background"));
            UI.Pump();
            Assert.True(notices.IsVisible);
            Assert.False(view.HideBackground);

            // The live status says the background is hidden while an item is live.
            vm.RunCommand(new Cantibeam.App.Services.RemoteCommand("item", 0));
            vm.LiveControl.IsBackgroundHidden = true;
            Assert.EndsWith("background hidden", vm.LiveControl.LiveStatus, StringComparison.Ordinal);
            Assert.Contains(Cantibeam.App.ViewModels.ShortcutMap.Actions, a => a.Id == "notices" && a.Default == "Ctrl+Shift+N");
        }
        finally
        {
            projector.Close();
            stageWindow.Close();
        }
    });

    [Fact]
    public Task Stage_layouts_show_the_next_slide_the_projector_or_only_the_time() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        var stageWindow = new ProjectorWindow(stage: true) { DataContext = vm, Width = 1280, Height = 720 };
        stageWindow.Show();
        try
        {
            UI.Pump();
            var lyrics = Find.Named<Cantibeam.App.Controls.SlideView>(stageWindow, "View");
            var picture = Find.Named<Border>(stageWindow, "StageProjector");
            var clock = Find.Named<StackPanel>(stageWindow, "StageClockPanel");
            Assert.True(lyrics.IsVisible);
            Assert.False(lyrics.WholeNextSlide);
            Assert.Equal(1, lyrics.StageTextScale);
            Assert.False(picture.IsVisible);
            Assert.False(clock.IsVisible);

            async Task Choose(StageLayout layout, int percent)
            {
                h.Settings.StageLayout = layout;
                h.Settings.StageTextPercent = percent;
                h.Dialogs.Options = () => true;
                await vm.ShowOptionsCommand.ExecuteAsync(null);
                UI.Pump();
            }

            await Choose(StageLayout.LyricsAndNext, 150);
            Assert.True(lyrics.WholeNextSlide);
            Assert.Equal(1.5, lyrics.StageTextScale);
            await Choose(StageLayout.LyricsAndProjector, 999);
            Assert.True(picture.IsVisible);
            Assert.Equal(2, vm.StageTextScale);
            Assert.Equal(320, picture.Width);
            await Choose(StageLayout.ClockAndTimers, 100);
            Assert.False(lyrics.IsVisible);
            Assert.False(Find.Named<Grid>(stageWindow, "StageBar").IsVisible);
            Assert.True(clock.IsVisible);
            Assert.True(Find.Named<TextBlock>(stageWindow, "StageBigClock").FontSize >= 180);
        }
        finally
        {
            stageWindow.Close();
        }
    });

    [Fact]
    public Task The_whole_next_slide_and_larger_text_are_drawn_on_the_stage() => UI.Run(() =>
    {
        var view = new Cantibeam.App.Controls.SlideView
        {
            StageMode = true,
            Slide = new Slide { Label = "Verse 1", Lines = ["One line", "Two line"] },
            NextSlide = new Slide { Lines = [.. Enumerable.Range(1, 30).Select(i => $"Next line {i}")] },
        };
        using var render = new Cantibeam.App.Tests.Controls.Render(view, 640, 360);
        var firstLine = Cantibeam.App.Tests.Controls.Render.CountNot(render.Capture(), Avalonia.Media.Colors.Black);
        view.WholeNextSlide = true;
        var wholeSlide = Cantibeam.App.Tests.Controls.Render.CountNot(render.Capture(), Avalonia.Media.Colors.Black);
        Assert.True(wholeSlide > firstLine, $"{wholeSlide} > {firstLine}");
        view.WholeNextSlide = false;
        view.StageTextScale = 2;
        Assert.True(Cantibeam.App.Tests.Controls.Render.CountNot(render.Capture(), Avalonia.Media.Colors.Black) > firstLine);
        return Task.CompletedTask;
    });
}
