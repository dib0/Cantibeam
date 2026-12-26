using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Cantibeam.App.Services;
using Cantibeam.App.ViewModels;
using Cantibeam.App.Views;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Settings;
using Cantibeam.Core.Songs;

namespace Cantibeam.App.Tests.Views;

/// <summary>
/// Every dialog the program opens, shown headless over an owner window and answered by its buttons. Some tests type
/// keys, and keyboard focus is shared by all headless windows, so these run alone.
/// </summary>
[Collection(nameof(SerialTests))]
public sealed class DialogServiceTests
{
    private sealed class Harness : IDisposable
    {
        private Harness(TestData data)
        {
            Data = data;
            Owner = new Window { Width = 800, Height = 600 };
            Owner.Show();
            Dialogs = new DialogService(Owner, data.Services);
        }

        public TestData Data { get; }

        public Window Owner { get; }

        public DialogService Dialogs { get; }

        public static async Task<Harness> CreateAsync() => new(await TestData.CreateAsync());

        public void Dispose()
        {
            foreach (var window in Owner.OwnedWindows.ToList())
            {
                window.Close();
            }

            Owner.Close();
            Data.Services.Recovery.Close();
            Data.Dispose();
        }
    }

    [Fact]
    public Task The_slideshow_window_returns_the_timing_on_OK_and_nothing_on_cancel() => UI.Run(async () =>
    {
        using var h = await Harness.CreateAsync();
        var shown = h.Dialogs.EditSlideshowAsync("Photos", 0, false);
        var window = await Find.Dialog<SlideshowWindow>(h.Owner);
        Find.Named<CheckBox>(window, "TimedBox").IsChecked = true;
        Find.Named<NumericUpDown>(window, "SecondsBox").Value = 6;
        Find.Named<CheckBox>(window, "LoopBox").IsChecked = true;
        Find.Click(window, "OK");
        var edited = await shown;
        Assert.Equal((6, true), (edited!.Seconds, edited.Loop));

        // A presentation has no name to change.
        shown = h.Dialogs.EditSlideshowAsync("news.pptx", 6, true, slides: true);
        window = await Find.Dialog<SlideshowWindow>(h.Owner);
        Assert.Equal("Presentation", window.Title);
        Assert.False(Find.Named<TextBox>(window, "NameBox").IsVisible);
        Find.Click(window, "OK");
        Assert.Equal(6, (await shown)!.Seconds);

        // Its slides can be chosen, with a small picture of each.
        var deck = new Core.Schedules.PresentationItem("news.pptx") { Pages = [.. Enumerable.Range(1, 3).Select(i => TestFiles.Png(h.Data.File($"{i:D3}.png")))] };
        shown = h.Dialogs.EditSlideshowAsync(deck.Title, 0, false, slides: true, deck);
        window = await Find.Dialog<SlideshowWindow>(h.Owner);
        Assert.Equal(3, Find.Named<ItemsControl>(window, "SlideList").ItemCount);
        Find.Button(window, "None").Command!.Execute(null);
        UI.Pump();
        Assert.False(Find.Button(window, "OK").IsEffectivelyEnabled);
        Find.Named<TextBox>(window, "SlidesBox").Text = "2-3";
        Find.Click(window, "OK");
        Assert.Equal("2, 3", (await shown)!.ChosenSlides);

        shown = h.Dialogs.EditSlideshowAsync("Photos", 6, true);
        window = await Find.Dialog<SlideshowWindow>(h.Owner);
        Find.Click(window, "Cancel");
        Assert.Null(await shown);
    });

    [Fact]
    public Task The_item_actions_window_returns_the_actions_on_OK_and_nothing_on_cancel() => UI.Run(async () =>
    {
        using var h = await Harness.CreateAsync();
        var item = new Core.Schedules.VideoItem("film.mp4");
        var shown = h.Dialogs.EditItemActionsAsync(new Cantibeam.App.ViewModels.ItemActionsViewModel(item, ["midi:Lights=note 1"]));
        var window = await Find.Dialog<ItemActionsWindow>(h.Owner);
        Find.Named<Button>(window, "AddActionButton").Command!.Execute(null);
        Find.Named<CheckBox>(window, "ContinueBox").IsChecked = true;
        UI.Pump();
        Assert.Equal(1, Find.Named<ItemsControl>(window, "ActionList").ItemCount);
        Find.Click(window, "OK");
        var edited = await shown;
        Assert.Equal("signal:Lights", Assert.Single(edited!.ToActions()).ToString());
        Assert.True(edited.ContinueWhenDone);

        shown = h.Dialogs.EditItemActionsAsync(new Cantibeam.App.ViewModels.ItemActionsViewModel(item, []));
        window = await Find.Dialog<ItemActionsWindow>(h.Owner);
        Find.Click(window, "Cancel");
        Assert.Null(await shown);
    });

    [Fact]
    public Task The_slide_editor_returns_the_slides() => UI.Run(async () =>
    {
        using var h = await Harness.CreateAsync();
        var shown = h.Dialogs.EditDesignAsync("Own", [], Core.Themes.Theme.Default, 0, false);
        var window = await Find.Dialog<DesignWindow>(h.Owner);
        Find.Named<Button>(window, "AddRectangleButton").Command!.Execute(null);
        Find.Click(window, "OK");
        Assert.Single((await shown)!.Page.Elements);

        shown = h.Dialogs.EditDesignAsync("Own", [], Core.Themes.Theme.Default, 0, false);
        window = await Find.Dialog<DesignWindow>(h.Owner);
        Find.Click(window, "Cancel");
        Assert.Null(await shown);
    });

    [Fact]
    public Task The_templates_window_saves_and_returns_the_choice() => UI.Run(async () =>
    {
        using var h = await Harness.CreateAsync();
        var folder = Path.Combine(h.Data.Services.Paths.Root, "templates-test");
        var current = new Core.Schedules.Schedule();
        current.Items.Add(new Core.Schedules.TextItem("Welcome", "Hello"));
        var vm = new Cantibeam.App.ViewModels.TemplatesViewModel(folder, Path.Combine(h.Data.Services.Paths.Root, "embedded"), current);

        var shown = h.Dialogs.ShowTemplatesAsync(vm);
        var window = await Find.Dialog<TemplatesWindow>(h.Owner);
        var list = Find.Named<ListBox>(window, "TemplateList");
        Assert.Equal(1, list.ItemCount);
        Assert.False(Find.Named<Button>(window, "DeleteTemplateButton").IsEffectivelyEnabled);
        Find.Named<TextBox>(window, "TemplateNameBox").Text = "Morning";
        Find.Named<Button>(window, "SaveTemplateButton").Command!.Execute(null);
        await UI.WaitFor(() => list.ItemCount == 2, what: "the saved template");
        Find.Click(window, "Make schedule");
        Assert.True(await shown);
        Assert.Equal("Morning", vm.SelectedTemplate!.Name);

        shown = h.Dialogs.ShowTemplatesAsync(vm);
        window = await Find.Dialog<TemplatesWindow>(h.Owner);
        Find.Click(window, "Cancel");
        Assert.False(await shown);
    });

    [Fact]
    public Task The_plan_picker_returns_the_chosen_plan() => UI.Run(async () =>
    {
        using var h = await Harness.CreateAsync();
        var client = new Cantibeam.Import.Songs.PlanningCenterPlans(() => new ViewModels.PlanningCenterScheduleTests.FakeServer());
        var shown = h.Dialogs.ChoosePlanAsync(client, "app");
        var window = await Find.Dialog<PlanPickerWindow>(h.Owner);
        Assert.False(Find.Named<Button>(window, "OkButton").IsEnabled);
        Find.Named<TextBox>(window, "SecretBox").Text = "secret";
        Find.Named<Button>(window, "FindButton").Command!.Execute(null);
        var list = Find.Named<ListBox>(window, "PlanList");
        await UI.WaitFor(() => list.ItemCount == 1, what: "the plans");
        Find.Click(window, "Make schedule");
        var picked = await shown;
        Assert.Equal("5", picked!.Choice!.Plan.PlanId);

        shown = h.Dialogs.ChoosePlanAsync(client, string.Empty);
        window = await Find.Dialog<PlanPickerWindow>(h.Owner);
        Find.Click(window, "Cancel");
        Assert.Null(await shown);
    });

    [Fact]
    public Task The_portal_window_links_lists_and_downloads() => UI.Run(async () =>
    {
        using var h = await Harness.CreateAsync();
        using var portal = new FakePortal();
        using var connection = new PortalConnection(h.Data.Services, portal);
        portal.Schedules.Add(new Cantibeam.Sync.Contracts.ScheduleSummaryDto(Guid.NewGuid(), DateOnly.FromDateTime(DateTime.Today), "Morning",
            Cantibeam.Sync.Contracts.ScheduleStatus.Final, DateTimeOffset.UtcNow, 1));
        var schedulePath = h.Data.File("p" + ScheduleFile.Extension);
        var schedule = new Schedule();
        schedule.Items.Add(new TextItem("Hello", "Hi"));
        await ScheduleFile.SaveAsync(schedule, schedulePath, embedMedia: true, TestContext.Current.CancellationToken);
        portal.Package = await File.ReadAllBytesAsync(schedulePath, TestContext.Current.CancellationToken);
        await connection.LinkAsync(new Uri("https://portal.example.org/"), u => FakePortal.ApproveAsync(u), TestContext.Current.CancellationToken);

        string? opened = null;
        var vm = new PortalViewModel(connection, h.Data.Services, h.Dialogs, path =>
        {
            opened = path;
            return Task.CompletedTask;
        }, null, null);
        var shown = h.Dialogs.ShowPortalAsync(vm);
        var window = await Find.Dialog<PortalWindow>(h.Owner);
        var list = Find.Named<ListBox>(window, "ScheduleList");
        await UI.WaitFor(() => list.ItemCount == 1, what: "the schedules");
        Assert.False(Find.Named<Button>(window, "LinkButton").IsVisible);
        Assert.True(Find.Named<Button>(window, "UnlinkButton").IsVisible);
        Find.Named<Button>(window, "DownloadButton").Command!.Execute(null);
        await shown.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken); // Closes once the schedule is opened.
        Assert.NotNull(opened);

        // Not linked: the address can be typed and Link is offered.
        await connection.UnlinkAsync(TestContext.Current.CancellationToken);
        shown = h.Dialogs.ShowPortalAsync(new PortalViewModel(connection, h.Data.Services, h.Dialogs, _ => Task.CompletedTask, null, null));
        window = await Find.Dialog<PortalWindow>(h.Owner);
        Assert.True(Find.Named<Button>(window, "LinkButton").IsVisible);
        Assert.True(Find.Named<TextBox>(window, "AddressBox").IsEnabled);
        Find.Click(window, "Close");
        await shown;
    });

    [Fact]
    public Task The_song_usage_window_lists_the_songs_used() => UI.Run(async () =>
    {
        using var h = await Harness.CreateAsync();
        await h.Data.Services.Songs.RecordUseAsync(new Song { Title = "Amazing Grace", Ccli = "22025" }, DateTimeOffset.Now, TestContext.Current.CancellationToken);
        var shown = h.Dialogs.ShowSongUsageAsync();
        var window = await Find.Dialog<SongUsageWindow>(h.Owner);
        var list = Find.Named<ListBox>(window, "UsageList");
        await UI.WaitFor(() => list.ItemCount == 1, what: "the usage to load");
        Find.Click(window, "Close");
        await shown;
    });

    [Fact]
    public Task The_service_check_window_lists_findings_and_returns_the_item_to_go_to() => UI.Run(async () =>
    {
        using var h = await Harness.CreateAsync();
        var item = new TextItem("Welcome", "Hi");
        var runs = 0;
        var shown = h.Dialogs.ShowServiceCheckAsync(() =>
        {
            runs++;
            return Task.FromResult<IReadOnlyList<CheckFinding>>([new(CheckLevel.Error, "Welcome: the file a.png was not found.", item)]);
        });
        var window = await Find.Dialog<ServiceCheckWindow>(h.Owner);
        await UI.WaitFor(() => runs == 1, what: "the check to run when the window opens");
        UI.Pump();
        var list = Find.Named<ListBox>(window, "FindingsList");
        Assert.Single(list.Items);
        Find.Button(window, "Check again").Command!.Execute(null);
        await UI.WaitFor(() => runs == 2, what: "the check to run again");
        list.SelectedIndex = 0;
        Find.Button(window, "Go to the item").Command!.Execute(null);
        Assert.Same(item, await shown);

        // Closed without choosing: nothing to go to.
        shown = h.Dialogs.ShowServiceCheckAsync(() => Task.FromResult<IReadOnlyList<CheckFinding>>([]));
        window = await Find.Dialog<ServiceCheckWindow>(h.Owner);
        Find.Click(window, "Close");
        Assert.Null(await shown);
    });

    [Fact]
    public Task Messages_and_questions_are_answered_with_their_buttons() => UI.Run(async () =>
    {
        using var h = await Harness.CreateAsync();
        var message = h.Dialogs.ShowMessageAsync("Title", "Something happened.");
        var window = await Find.Dialog<MessageWindow>(h.Owner);
        Assert.Equal("Title", window.Title);
        Find.Click(window, "OK");
        await message;

        var yes = h.Dialogs.ConfirmAsync("Delete", "Delete it?", "Delete");
        Find.Click(await Find.Dialog<MessageWindow>(h.Owner), "Delete");
        Assert.True(await yes);

        var no = h.Dialogs.ConfirmAsync("Delete", "Delete it?");
        Find.Click(await Find.Dialog<MessageWindow>(h.Owner), "Cancel");
        Assert.False(await no);

        foreach (var (button, choice) in new[] { ("Save", UnsavedChoice.Save), ("Don't save", UnsavedChoice.Discard), ("Cancel", UnsavedChoice.Cancel) })
        {
            var asked = h.Dialogs.AskToSaveAsync("Unsaved", "Save it?");
            Find.Click(await Find.Dialog<MessageWindow>(h.Owner), button);
            Assert.Equal(choice, await asked);
        }

        // Closing the question with its cross loses nothing.
        var closed = h.Dialogs.AskToSaveAsync("Unsaved", "Save it?");
        (await Find.Dialog<MessageWindow>(h.Owner)).Close();
        Assert.Equal(UnsavedChoice.Cancel, await closed);
    });

    [Fact]
    public Task File_pickers_answer_nothing_without_a_desktop() => UI.Run(async () =>
    {
        using var h = await Harness.CreateAsync();
        h.Data.Services.Settings.LastScheduleDirectory = h.Data.Root;
        Assert.Null(await h.Dialogs.OpenFileAsync("Open", new FileFilter("Schedules", "*.cbschedule")));
        Assert.Empty(await h.Dialogs.OpenFilesAsync("Open"));
        h.Data.Services.Settings.LastScheduleDirectory = Path.Combine(h.Data.Root, "gone");
        Assert.Null(await h.Dialogs.SaveFileAsync("Save", "service", new FileFilter("Schedules", "*.cbschedule")));
        Assert.Null(await h.Dialogs.SaveFileAsync("Save", "service"));

        // The headless platform has no launcher, so nothing opens on this computer.
        await h.Dialogs.OpenExternallyAsync(Path.Combine(h.Data.Root, "file.pdf"));
    });

    [Fact]
    public Task The_song_editor_keeps_a_draft_and_returns_the_edited_song() => UI.Run(async () =>
    {
        using var h = await Harness.CreateAsync();
        using var server = new FakeAiServer(FakeAiServer.OpenAiText("Vers 1\nWoorden"));
        h.Data.Services.Settings.AiProvider = AiProvider.Custom;
        h.Data.Services.Settings.AiBaseUrl = server.OpenAiBase.ToString();
        h.Data.Services.Settings.AiModel = "test";

        var editing = h.Dialogs.EditSongAsync(new Song { Title = "Grace", Lyrics = "Verse 1\nWords" });
        var window = await Find.Dialog<SongEditorWindow>(h.Owner);
        var vm = (SongEditorViewModel)window.DataContext!;
        Assert.True(vm.CanUseAi);
        vm.Title = "Changed";

        // A copy is written a few seconds after a change, for crash recovery.
        var draft = Path.Combine(h.Data.Paths.RecoveryDirectory, h.Data.Services.Recovery.SessionId + ".song.json");
        await UI.WaitFor(() => File.Exists(draft), 8000, "the song draft");

        Find.Click(window, "Add translation");
        Assert.Single(vm.Translations);

        // Enter in the language box translates instead of pressing Save.
        var box = Find.Named<AutoCompleteBox>(window, "AutoTranslateLanguageBox");
        vm.AutoTranslateLanguage = "Nederlands";
        var tabs = window.GetLogicalDescendants().OfType<TabControl>().First();
        tabs.SelectedItem = tabs.Items.OfType<TabItem>().First(t => t.Header as string == "Translations");
        UI.Pump();
        box.Focus();
        UI.Pump();
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
        await UI.WaitFor(() => vm.Translations.Any(t => t.Language == "Nederlands"), what: "the translation");
        Assert.True(window.IsVisible);
        window.KeyPress(Key.A, RawInputModifiers.None, PhysicalKey.A, "a");

        Find.Click(window, "Save");
        var song = await editing;
        Assert.Equal("Changed", song!.Title);
        Assert.Equal("Vers 1\nWoorden", song.Translations["Nederlands"]);
        Assert.False(File.Exists(draft));

        // Cancelled: nothing comes back. A title is needed to save.
        var cancelled = h.Dialogs.EditSongAsync(new Song { Title = "Other" });
        window = await Find.Dialog<SongEditorWindow>(h.Owner);
        ((SongEditorViewModel)window.DataContext!).Title = " ";
        Find.Button(window, "Save").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.True(window.IsVisible);
        Find.Click(window, "Cancel");
        Assert.Null(await cancelled);
    });

    [Theory]
    [InlineData(true, "Change the song in the library too")]
    [InlineData(false, "Add the song to the library too")]
    public Task The_song_editor_asks_whether_a_schedule_song_changes_in_the_library(bool isInLibrary, string choice) => UI.Run(async () =>
    {
        using var h = await Harness.CreateAsync();
        var editing = h.Dialogs.EditScheduleSongAsync(new Song { Title = "Grace", Lyrics = "Verse 1\nWords" }, isInLibrary);
        var window = await Find.Dialog<SongEditorWindow>(h.Owner);
        var box = Find.Named<CheckBox>(window, "AlsoInLibraryBox");
        Assert.True(box.IsEffectivelyVisible);
        Assert.Equal(choice, box.Content);
        Assert.False(box.IsChecked);
        Find.Click(window, "Save");
        Assert.False((await editing)!.InLibrary);

        editing = h.Dialogs.EditScheduleSongAsync(new Song { Title = "Grace" }, isInLibrary);
        window = await Find.Dialog<SongEditorWindow>(h.Owner);
        Find.Named<CheckBox>(window, "AlsoInLibraryBox").IsChecked = true;
        Find.Click(window, "Save");
        Assert.True((await editing)!.InLibrary);

        // A song of the library itself has no such choice.
        var library = h.Dialogs.EditSongAsync(new Song { Title = "Grace" });
        window = await Find.Dialog<SongEditorWindow>(h.Owner);
        Assert.False(Find.Named<CheckBox>(window, "AlsoInLibraryBox").IsEffectivelyVisible);
        Find.Click(window, "Cancel");
        Assert.Null(await library);
    });

    [Fact]
    public Task Progress_shows_steps_and_stops_when_closed() => UI.Run(async () =>
    {
        using var h = await Harness.CreateAsync();
        var result = await h.Dialogs.RunWithProgressAsync("Reading", "Starting", async (step, token) =>
        {
            step("Second step");
            await Task.Delay(300, token);
            return "done";
        });
        Assert.Equal("done", result);

        // Work that finishes before the window even opens closes it straight away.
        Assert.Equal("quick", await ProgressWindow.RunAsync(h.Owner, "Quick", "Start", (_, _) => Task.FromResult("quick")));

        var started = new TaskCompletionSource();
        var stopped = h.Dialogs.RunWithProgressAsync<string>("Waiting", "Starting", async (_, token) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            return "never";
        });
        await started.Task;
        var window = await Find.Dialog<ProgressWindow>(h.Owner);
        Find.Click(window, "Stop");
        Assert.Null(await stopped);

        await Assert.ThrowsAsync<InvalidDataException>(() => h.Dialogs.RunWithProgressAsync<string>("Failing", "Starting", (_, _) => throw new InvalidDataException("bad")));
    });

    [Fact]
    public Task Progress_bar_shows_how_far_and_stops_when_cancelled() => UI.Run(async () =>
    {
        using var h = await Harness.CreateAsync();
        var shown = new TaskCompletionSource();
        var go = new TaskCompletionSource();
        var running = h.Dialogs.RunWithProgressBarAsync("Downloading", "Asking", async (report, token) =>
        {
            report("Halfway", 0.5);
            shown.SetResult();
            await go.Task.WaitAsync(token);
            return "done";
        });
        await shown.Task;
        var window = await Find.Dialog<ProgressBarWindow>(h.Owner);
        var bar = window.GetLogicalDescendants().OfType<ProgressBar>().Single();
        await UI.WaitFor(() => !bar.IsIndeterminate, what: "the progress");
        Assert.Equal(50, bar.Value);
        Assert.Equal("Halfway", window.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Name == "ProgressText").Text);
        go.SetResult();
        Assert.Equal("done", await running);

        // Work that finishes before the window even opens closes it straight away.
        Assert.Equal("quick", await ProgressBarWindow.RunAsync(h.Owner, "Quick", "Start", (_, _) => Task.FromResult("quick")));

        var started = new TaskCompletionSource();
        var stopped = h.Dialogs.RunWithProgressBarAsync<string>("Waiting", "Starting", async (_, token) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            return "never";
        });
        await started.Task;
        window = await Find.Dialog<ProgressBarWindow>(h.Owner);
        Assert.True(window.GetLogicalDescendants().OfType<ProgressBar>().Single().IsIndeterminate);
        Find.Click(window, "Cancel");
        Assert.Null(await stopped);

        await Assert.ThrowsAsync<InvalidDataException>(() => h.Dialogs.RunWithProgressBarAsync<string>("Failing", "Starting", (_, _) => throw new InvalidDataException("bad")));
    });

    [Fact]
    public Task Options_are_applied_only_with_OK() => UI.Run(async () =>
    {
        using var h = await Harness.CreateAsync();
        var settings = h.Data.Services.Settings;

        var cancelled = h.Dialogs.ShowOptionsAsync();
        var window = await Find.Dialog<OptionsWindow>(h.Owner);
        ((OptionsViewModel)window.DataContext!).ChurchCcliNumber = "999";
        Find.Click(window, "Cancel");
        Assert.False(await cancelled);
        Assert.NotEqual("999", settings.ChurchCcliNumber);

        var ok = h.Dialogs.ShowOptionsAsync();
        window = await Find.Dialog<OptionsWindow>(h.Owner);
        var vm = (OptionsViewModel)window.DataContext!;
        Assert.Contains(vm.ProjectorScreens, s => s.ToString().Contains("(primary)", StringComparison.Ordinal));
        vm.ChurchCcliNumber = "999";
        vm.UiThemeChoice = vm.UiThemes.First(t => t.Value == UiTheme.Dark);
        await vm.ChooseLogoCommand.ExecuteAsync(null); // No file picker here: nothing chosen.
        // The AI-assistant connection is under Advanced, apart from the everyday network settings.
        var tabs = window.GetLogicalDescendants().OfType<TabControl>().Single();
        var advanced = tabs.Items.OfType<TabItem>().Last();
        Assert.Equal(Loc.T("Advanced"), advanced.Header);
        var network = tabs.Items.OfType<TabItem>().Single(t => Equals(t.Header, Loc.T("Network")));
        bool HasMcp(TabItem tab) => tab.Content is Control c && c.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == Loc.T("AI ASSISTANTS"));
        Assert.True(HasMcp(advanced));
        Assert.False(HasMcp(network));

        vm.McpEnabled = true;
        await vm.CopyMcpTokenCommand.ExecuteAsync(null);
        Find.Click(window, "OK");
        Assert.True(await ok);
        Assert.Equal("999", settings.ChurchCcliNumber);
        Assert.Equal(Avalonia.Styling.ThemeVariant.Dark, Avalonia.Application.Current!.RequestedThemeVariant);
        MainWindow.ApplyUiTheme(UiTheme.System);
        Assert.Equal(Avalonia.Styling.ThemeVariant.Default, Avalonia.Application.Current.RequestedThemeVariant);
        MainWindow.ApplyUiTheme(UiTheme.Light);
    });

    [Fact]
    public Task Announcements_countdowns_and_song_sheets_come_back_only_when_confirmed() => UI.Run(async () =>
    {
        using var h = await Harness.CreateAsync();
        var announcement = h.Dialogs.EditAnnouncementAsync("Welcome", "Coffee after the service");
        Find.Click(await Find.Dialog<AnnouncementWindow>(h.Owner), "OK");
        Assert.Equal("Coffee after the service", (await announcement)!.Text);

        var empty = h.Dialogs.EditAnnouncementAsync("Welcome", " ");
        Find.Click(await Find.Dialog<AnnouncementWindow>(h.Owner), "OK");
        Assert.Null(await empty);

        // A title line or a link alone is enough.
        var titled = h.Dialogs.EditAnnouncementAsync("Welcome", " ", heading: "Youth weekend", link: "https://example.org");
        var titledWindow = await Find.Dialog<AnnouncementWindow>(h.Owner);
        Assert.Equal("Youth weekend", Find.Named<TextBox>(titledWindow, "HeadingBox").Text);
        Assert.Equal("https://example.org", Find.Named<TextBox>(titledWindow, "LinkBox").Text);
        Find.Click(titledWindow, "OK");
        var result = (await titled)!;
        Assert.True(result.HasLink);
        Assert.Equal("Youth weekend", result.Heading);

        // The slides can move on by themselves.
        var timed = h.Dialogs.EditAnnouncementAsync("Welcome", "Text", seconds: 9, startAgain: true);
        var timedWindow = await Find.Dialog<AnnouncementWindow>(h.Owner);
        Assert.True(Find.Named<CheckBox>(timedWindow, "TimedBox").IsChecked);
        Assert.True(Find.Named<CheckBox>(timedWindow, "LoopBox").IsChecked);
        Find.Named<NumericUpDown>(timedWindow, "SecondsBox").Value = 7;
        Find.Click(timedWindow, "OK");
        var timing = (await timed)!.Timing;
        Assert.Equal((7, true), (timing.Seconds, timing.Loop));

        var cancelled = h.Dialogs.EditAnnouncementAsync("Welcome", "Text");
        Find.Click(await Find.Dialog<AnnouncementWindow>(h.Owner), "Cancel");
        Assert.Null(await cancelled);

        var countdown = h.Dialogs.EditCountdownAsync("Start", new CountdownSpec { Duration = TimeSpan.FromMinutes(5) });
        Find.Click(await Find.Dialog<CountdownWindow>(h.Owner), "OK");
        Assert.NotNull(await countdown);
        var noCountdown = h.Dialogs.EditCountdownAsync("Start", new CountdownSpec());
        Find.Click(await Find.Dialog<CountdownWindow>(h.Owner), "Cancel");
        Assert.Null(await noCountdown);

        var songs = new[] { new Song { Title = "Grace", Lyrics = "Verse 1\nWords" } };
        var sheet = h.Dialogs.ShowSongSheetOptionsAsync(songs);
        Find.Click(await Find.Dialog<SongSheetWindow>(h.Owner), "Save and print...");
        Assert.NotNull(await sheet);
        var noSheet = h.Dialogs.ShowSongSheetOptionsAsync(songs);
        Find.Click(await Find.Dialog<SongSheetWindow>(h.Owner), "Cancel");
        Assert.Null(await noSheet);
    });

    [Fact]
    public Task Notices_are_added_with_Enter() => UI.Run(async () =>
    {
        using var h = await Harness.CreateAsync();
        var board = new NoticeBoard();
        var showing = h.Dialogs.ShowNoticesAsync(board);
        var window = await Find.Dialog<NoticesWindow>(h.Owner);
        var vm = (NoticesViewModel)window.DataContext!;
        vm.NewText = "Car with lights on";
        Find.Named<TextBox>(window, "NoticeText").Focus();
        UI.Pump();
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
        Assert.Single(board.Notices);

        // Without text, Enter does nothing.
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
        window.KeyPress(Key.A, RawInputModifiers.None, PhysicalKey.A, "a");
        Assert.Single(board.Notices);
        Find.Click(window, "Close");
        await showing;
    });

    [Fact]
    public Task Import_and_theme_windows_open_and_close() => UI.Run(async () =>
    {
        using var h = await Harness.CreateAsync();
        var quelea = h.Dialogs.ShowQueleaImportAsync();
        var queleaWindow = await Find.Dialog<QueleaImportWindow>(h.Owner);
        Find.Click(queleaWindow, "Browse...");
        Find.Click(queleaWindow, "Close");
        await quelea;

        var songs = h.Dialogs.ShowSongImportAsync();
        var songWindow = await Find.Dialog<SongImportWindow>(h.Owner);
        var vm = (SongImportViewModel)songWindow.DataContext!;
        Find.Click(songWindow, vm.BrowseText);
        vm.Format = Cantibeam.Import.Songs.SongFormats.All.First(f => f.Source == Cantibeam.Import.Songs.ImportSource.Folder);
        Find.Click(songWindow, vm.BrowseText);
        Find.Click(songWindow, "Close");
        Assert.Equal(0, await songs);

        var themes = h.Dialogs.ShowThemesAsync();
        var themesWindow = await Find.Dialog<ThemesWindow>(h.Owner);
        Assert.IsType<ThemesViewModel>(themesWindow.DataContext);
        Find.Click(themesWindow, "Close");
        await themes;
    });

    [Fact]
    public Task Import_windows_stay_open_while_importing() => UI.Run(async () =>
    {
        using var h = await Harness.CreateAsync();
        var data = h.Data;
        var file = data.File("song.cho");
        await File.WriteAllTextAsync(file, "{title: Imported}\n[G]Words\n", TestContext.Current.CancellationToken);
        using var songVm = new SongImportViewModel(data.Services);
        songVm.Format = Cantibeam.Import.Songs.SongFormats.All.First(f => f.Key.Contains("chordpro", StringComparison.OrdinalIgnoreCase));
        songVm.Paths = [file];
        var songWindow = new SongImportWindow { DataContext = songVm };
        songWindow.Show();
        UI.Pump();

        // Closing is refused until the import has finished.
        var running = songVm.ImportCommand.ExecuteAsync(null);
        Assert.True(songVm.IsRunning);
        songWindow.Close();
        Assert.True(songWindow.IsVisible);
        await running;
        songWindow.Close();
        Assert.False(songWindow.IsVisible);

        using var queleaVm = new QueleaImportViewModel(data.Services) { Folder = data.Root };
        var queleaWindow = new QueleaImportWindow { DataContext = queleaVm };
        queleaWindow.Show();
        var importing = queleaVm.ImportCommand.ExecuteAsync(null);
        if (queleaVm.IsRunning)
        {
            queleaWindow.Close();
            Assert.True(queleaWindow.IsVisible);
        }

        await importing;
        queleaWindow.Close();
        Assert.False(queleaWindow.IsVisible);
    });

    [Fact]
    public Task The_name_window_returns_what_was_typed_and_nothing_on_cancel() => UI.Run(async () =>
    {
        using var h = await Harness.CreateAsync();
        var asked = h.Dialogs.AskNameAsync("Rename", "Name in the schedule", "news.pptx", "Leave the name empty to show the name of the file again.");
        var window = await Find.Dialog<NameWindow>(h.Owner);
        Assert.Equal("Rename", window.Title);
        var box = Assert.Single(window.GetLogicalDescendants().OfType<TextBox>());
        Assert.Equal("news.pptx", box.Text);
        Assert.Contains(window.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == "Leave the name empty to show the name of the file again.");
        box.Text = "Sermon";
        Find.Click(window, "OK");
        Assert.Equal("Sermon", await asked);

        // An emptied box is an answer too; Cancel is none.
        asked = h.Dialogs.AskNameAsync("Rename", "Name in the schedule", "Sermon");
        window = await Find.Dialog<NameWindow>(h.Owner);
        Assert.Single(window.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text is { Length: > 0 } text && text != "OK" && text != "Cancel");
        Assert.Single(window.GetLogicalDescendants().OfType<TextBox>()).Text = null;
        Find.Click(window, "OK");
        Assert.Equal(string.Empty, await asked);

        asked = h.Dialogs.AskNameAsync("Rename", "Name in the schedule", "Sermon");
        Find.Click(await Find.Dialog<NameWindow>(h.Owner), "Cancel");
        Assert.Null(await asked);
    });
}
