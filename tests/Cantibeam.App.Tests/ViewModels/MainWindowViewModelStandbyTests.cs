using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;

namespace Cantibeam.App.Tests.ViewModels;

/// <summary>A standby computer following a main computer, both as the main window runs them, over real HTTPS.</summary>
public sealed class MainWindowViewModelStandbyTests
{
    private const string Token = "a-control-token-of-enough-length";

    private static async Task WaitFor(Func<bool> condition, string what, int milliseconds = 20000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, $"Waited in vain for {what}.");
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
    }

    private static async Task ServeAsync(MainHarness main, bool on)
    {
        main.Settings.RemoteEnabled = on;
        await main.Vm.ApplyRemoteSettingsAsync();
    }

    [Fact]
    public Task A_standby_takes_over_the_screen_with_the_same_slide_and_hands_it_back() => UI.Run(async () =>
    {
        using var main = await MainHarness.CreateAsync();
        main.Vm.InsertItem(new SongItem(new Song { Title = "Psalm 42", Lyrics = "Verse 1\nOne\n\nVerse 2\nTwo\n\nVerse 3\nThree" }), 0);
        main.Vm.InsertItem(new TextItem("Notices", "Coffee"), 1);
        main.Settings.RemotePort = FakeAiServer.FreePort();
        main.Settings.RemoteControlPort = FakeAiServer.FreePort();
        main.Settings.RemoteHttps = true;
        main.Settings.ControlApiEnabled = true;
        main.Settings.ControlTokenValue = Token;
        await ServeAsync(main, on: true);

        using var standby = await MainHarness.CreateAsync();
        var vm = standby.Vm;
        standby.Settings.StandbyEnabled = true;
        standby.Settings.StandbyAddress = $"https://127.0.0.1:{main.Settings.RemoteControlPort}";
        standby.Settings.StandbyTokenValue = Token;
        standby.Settings.StandbyTakeoverSeconds = 2;
        await vm.ApplyStandbySettingsAsync();
        await vm.ApplyStandbySettingsAsync(); // The same settings: kept following.
        Assert.True(vm.IsStandby);

        // It takes over the main computer's schedule, and trusts its certificate from then on.
        await WaitFor(() => vm.ScheduleItems.Count == 2, "the schedule");
        Assert.Equal(["Psalm 42", "Notices"], vm.ScheduleItems.Select(i => i.Title));
        Assert.Null(vm.Document.FilePath);
        Assert.Matches("^[0-9A-F]{64}$", standby.Settings.StandbyCertificate ?? string.Empty);
        Assert.StartsWith("Standby: following 127.0.0.1", vm.StandbyStatus, StringComparison.Ordinal);

        // Changes on the main computer reach the standby; without mirroring nothing shows here yet.
        main.Vm.SelectedScheduleItem = main.Vm.ScheduleItems[0];
        main.Vm.GoLiveCommand.Execute(null);
        main.Vm.Live.SelectedIndex = 1;
        main.Vm.InsertItem(new TextItem("Blessing", "Go in peace"), 2);
        await WaitFor(() => vm.ScheduleItems.Count == 3 && vm.StandbyStatus.Contains("(live: Psalm 42)", StringComparison.Ordinal), "the change");
        Assert.Null(vm.Live.Item);
        Assert.False(standby.Projector.IsProjectorOpen);

        // The main computer goes away without a word: the standby shows the same slide on its projector.
        await ServeAsync(main, on: false);
        await WaitFor(() => vm.IsStandbyTakenOver, "the takeover");
        Assert.Same(vm.ScheduleItems[0], vm.Live.Item);
        Assert.Equal(1, vm.Live.SelectedIndex);
        Assert.True(standby.Projector.IsProjectorOpen);
        Assert.Contains(vm.Problems.Entries, p => p.Message == "The main computer stopped answering. This computer took over the projector.");
        Assert.StartsWith("Standby: this computer took over the screen", vm.StandbyStatus, StringComparison.Ordinal);

        // It comes back: the operator hands the screen back when it is ready, not before.
        await ServeAsync(main, on: true);
        await WaitFor(() => vm.StandbyStatus.Contains("answers again", StringComparison.Ordinal), "the main computer to be back");
        Assert.True(vm.IsStandbyTakenOver);
        Assert.True(vm.HandBackCommand.CanExecute(null));
        vm.HandBackCommand.Execute(null);
        Assert.False(vm.IsStandbyTakenOver);
        Assert.Null(vm.Live.Item);
        Assert.False(standby.Projector.IsProjectorOpen);

        // Mirroring: what the main computer shows is shown here all the time, black screen included.
        standby.Settings.StandbyMirror = true;
        await vm.ApplyStandbySettingsAsync();
        await WaitFor(() => vm.Live.Item?.Title == "Psalm 42" && vm.Live.SelectedIndex == 1, "the mirror");
        main.Vm.LiveControl.IsBlack = true;
        main.Vm.Live.SelectedIndex = 2;
        await WaitFor(() => vm.LiveControl.IsBlack && vm.Live.SelectedIndex == 2, "the black screen");

        // An item the standby does not have (yet) is shown from the words the main computer sent.
        vm.ShowStandbyState(new Cantibeam.App.Services.StandbyState
        {
            Title = "Not here",
            LiveItem = 7,
            Index = 1,
            Slides = [new("Verse 1", ["First"]), new("Verse 2", ["Second"])],
        });
        Assert.Equal("Not here", vm.Live.Item?.Title);
        Assert.Equal(1, vm.Live.SelectedIndex);
        vm.ShowStandbyState(new Cantibeam.App.Services.StandbyState());
        Assert.Null(vm.Live.Item);

        // A main computer in another language: its title of a part of a presentation is written differently.
        var deck = new Cantibeam.Core.Schedules.PresentationItem(standby.Data.File("news.pdf"))
        {
            Pages = [TestFiles.Png(standby.Data.File("001.png")), TestFiles.Png(standby.Data.File("002.png"))],
            SlideNumbers = "2",
        };
        vm.InsertItem(deck, 0);
        vm.ShowStandbyState(new Cantibeam.App.Services.StandbyState { Title = "news.pdf (dia's 2)", LiveItem = 0, Slides = [new("Dia 2", [])] });
        Assert.Same(deck, vm.Live.Item);

        // Turned off: it stops following.
        standby.Settings.StandbyEnabled = false;
        await vm.ApplyStandbySettingsAsync();
        Assert.False(vm.IsStandby);
        Assert.Equal(string.Empty, vm.StandbyStatus);
    });

    [Fact]
    public Task A_main_computer_with_nothing_live_is_not_taken_over() => UI.Run(async () =>
    {
        using var main = await MainHarness.CreateAsync();
        main.Settings.RemotePort = FakeAiServer.FreePort();
        main.Settings.RemoteControlPort = FakeAiServer.FreePort();
        main.Settings.RemoteHttps = false;
        main.Settings.ControlApiEnabled = true;
        main.Settings.ControlTokenValue = Token;
        await ServeAsync(main, on: true);

        using var standby = await MainHarness.CreateAsync();
        var vm = standby.Vm;
        standby.Settings.StandbyEnabled = true;
        standby.Settings.StandbyAddress = $"http://127.0.0.1:{main.Settings.RemoteControlPort}";
        standby.Settings.StandbyTokenValue = Token;
        standby.Settings.StandbyTakeoverSeconds = 2;
        await vm.ApplyStandbySettingsAsync();
        await WaitFor(() => vm.StandbyStatus.StartsWith("Standby: following", StringComparison.Ordinal), "following");

        await ServeAsync(main, on: false);
        await WaitFor(() => vm.StandbyStatus.Contains("nothing was live", StringComparison.Ordinal), "the main computer to be lost");
        Assert.False(vm.IsStandbyTakenOver);
        Assert.False(standby.Projector.IsProjectorOpen);

        // A wrong token is said so.
        await ServeAsync(main, on: true);
        standby.Settings.StandbyTokenValue = "a-wrong-token-of-enough-length-x";
        await vm.ApplyStandbySettingsAsync();
        await WaitFor(() => vm.StandbyStatus.Contains("refuses the token", StringComparison.Ordinal), "the refusal");
    });
}
