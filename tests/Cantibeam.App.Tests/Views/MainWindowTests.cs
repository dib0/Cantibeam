using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Cantibeam.App.Services;
using Cantibeam.App.ViewModels;
using Cantibeam.App.Views;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;
using Cantibeam.Core.Storage;

namespace Cantibeam.App.Tests.Views;

/// <summary>
/// The main window on a temporary data folder: start-up, keyboard, drag and drop, menus and closing. Keyboard focus
/// is shared by all headless windows, so these run alone.
/// </summary>
[Collection(nameof(SerialTests))]
public sealed class MainWindowTests
{
    private sealed class Harness : IAsyncDisposable
    {
        private Harness(string root, MainWindow window)
        {
            Root = root;
            Window = window;
        }

        public string Root { get; }

        public MainWindow Window { get; }

        public MainWindowViewModel Vm => (MainWindowViewModel)Window.DataContext!;

        public string Scratch(string name)
        {
            var dir = Directory.CreateDirectory(Path.Combine(Root, "scratch")).FullName;
            return Path.Combine(dir, name);
        }

        /// <summary>A data folder with one song, and the Quelea import already offered, then the window on it.</summary>
        public static async Task<Harness> OpenAsync(string[]? args = null, Action<string>? prepare = null)
        {
            var root = Directory.CreateTempSubdirectory("cantibeam-main-").FullName;
            using (var services = await AppServices.StartAsync(new AppPaths(root), TestContext.Current.CancellationToken))
            {
                await services.Songs.SaveAsync(new Core.Songs.Song { Title = "Amazing Grace", Lyrics = "Verse 1\nAmazing grace\n\nVerse 2\nThrough many dangers" }, TestContext.Current.CancellationToken);
                await services.Songs.SaveAsync(new Core.Songs.Song { Title = "Be Thou My Vision", Lyrics = "Verse 1\nBe thou my vision" }, TestContext.Current.CancellationToken);
                services.Settings.QueleaImportOffered = true;
                services.Settings.StageScreen = 0;
                services.Settings.AutoBackup = false;
                await services.SaveSettingsAsync();
            }

            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            prepare?.Invoke(root);
            var window = new MainWindow(args ?? []) { DataPaths = new AppPaths(root), Width = 1400, Height = 900 };
            window.Show();
            window.Activate();
            var harness = new Harness(root, window);
            await UI.WaitFor(() => window.DataContext is MainWindowViewModel vm && (vm.StatusText.StartsWith("Songs:", StringComparison.Ordinal) || vm.ScheduleItems.Count > 0), 20000, "the main window to start");
            UI.Pump();
            return harness;
        }

        public async Task CloseAsync()
        {
            if (!Window.IsVisible)
            {
                return;
            }

            Window.Close();
            UI.Pump();
            if (Window.OwnedWindows.OfType<MessageWindow>().FirstOrDefault(w => w.IsVisible) is { } question)
            {
                Find.Click(question, "Don't save");
            }

            await UI.WaitFor(() => !Window.IsVisible, what: "the window to close");
        }

        public async ValueTask DisposeAsync()
        {
            await CloseAsync();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            for (var attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    Directory.Delete(Root, recursive: true);
                    return;
                }
                catch (IOException)
                {
                    await Task.Delay(100);
                }
                catch (UnauthorizedAccessException)
                {
                    await Task.Delay(100);
                }
            }
        }
    }

    private static void Press(Window window, Key key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, PhysicalKey.None, null);
        window.KeyRelease(key, modifiers, PhysicalKey.None, null);
        UI.Pump();
    }

    private static IInputElement? Focused(Window window) => window.FocusManager?.GetFocusedElement();

    private static T Control<T>(Window window, string name)
        where T : Control => Find.Named<T>(window, name);

    [Fact]
    public Task The_window_opens_as_it_was_closed() => UI.Run(async () =>
    {
        await using var h = await Harness.OpenAsync();
        MainWindow Reopened()
        {
            var window = new MainWindow { DataPaths = new AppPaths(h.Root) };
            window.RestorePlacement();
            return window;
        }

        var file = new AppPaths(h.Root).WindowFile;
        Assert.Equal(WindowStartupLocation.CenterScreen, Reopened().WindowStartupLocation); // Never closed yet.

        // Maximised, and then minimised when it closes: it opens maximised, and goes back to the size before that.
        h.Window.Position = new PixelPoint(50, 60);
        h.Window.Width = 1200;
        h.Window.Height = 700;
        UI.Pump();
        h.Window.WindowState = WindowState.Maximized;
        UI.Pump();
        h.Window.WindowState = WindowState.Minimized;
        UI.Pump();
        await h.CloseAsync();
        var closed = WindowPlacement.Load(file)!;
        Assert.NotNull(closed.Screen);
        Assert.Equal(new WindowPlacement(50, 60, 1200, 700, true, closed.Screen), closed);
        var maximised = Reopened();
        Assert.Equal((WindowState.Maximized, new PixelPoint(50, 60), 1200d, 700d), (maximised.WindowState, maximised.Position, maximised.Width, maximised.Height));

        new WindowPlacement(50, 60, 1200, 700, false).Save(file);
        Assert.Equal(WindowState.Normal, Reopened().WindowState);

        // The screen it was on is gone: the usual place, and still maximised.
        new WindowPlacement(90000, 60, 1200, 700, true).Save(file);
        var elsewhere = Reopened();
        Assert.Equal((WindowStartupLocation.CenterScreen, WindowState.Maximized), (elsewhere.WindowStartupLocation, elsewhere.WindowState));

        // Another screen at the same place, as the projector of another building.
        (closed with { Screen = "Beamer|1024x768" }).Save(file);
        Assert.Equal(WindowStartupLocation.CenterScreen, Reopened().WindowStartupLocation);

        await File.WriteAllTextAsync(file, "{ damaged", TestContext.Current.CancellationToken);
        Assert.Null(WindowPlacement.Load(file));
        Assert.Equal(WindowStartupLocation.CenterScreen, Reopened().WindowStartupLocation);
    });

    [Theory]
    [InlineData(-7, 0, 0)] // Against the left edge, with its invisible border outside the screen.
    [InlineData(2000, 100, 1)]
    [InlineData(1900, 100, 1)] // Mostly on the second screen.
    [InlineData(-1150, 100, null)] // Only a corner is left.
    [InlineData(100, 1070, null)] // Below the usable area.
    public void A_window_only_goes_back_to_a_screen_where_it_can_be_moved(int x, int y, int? screen) =>
        Assert.Equal(screen, new WindowPlacement(x, y, 1200, 700, false).ScreenAmong([(new PixelRect(0, 0, 1920, 1040), 1), (new PixelRect(1920, 0, 1920, 1080), 1)]));

    [Fact]
    public Task Shift_letters_and_digits_jump_to_sections_and_plain_B_stays_black() => UI.Run(async () =>
    {
        await using var h = await Harness.OpenAsync();
        var vm = h.Vm;
        vm.InsertItem(new SongItem(new Core.Songs.Song { Title = "Song", Lyrics = "Verse 1\nOne\n\nChorus\nRefrain\n\nVerse 2\nTwo\n\nBridge\nOver" }), 0);
        vm.SelectedScheduleItem = vm.ScheduleItems[0];
        vm.GoLiveCommand.Execute(null);
        UI.Pump();
        Control<ListBox>(h.Window, "LiveList").ContainerFromIndex(0)!.Focus();
        UI.Pump();

        Press(h.Window, Key.B, RawInputModifiers.Shift);
        Assert.Equal("Bridge", vm.Live.CurrentSlide!.Label);
        Press(h.Window, Key.V, RawInputModifiers.Shift);
        Press(h.Window, Key.D2);
        Assert.Equal("Verse 2", vm.Live.CurrentSlide!.Label);
        Press(h.Window, Key.C, RawInputModifiers.Shift);
        Press(h.Window, Key.NumPad1); // C has no numbers: the digit changes nothing
        Assert.Equal("Chorus", vm.Live.CurrentSlide!.Label);
        Assert.False(vm.LiveControl.IsBlack);
        Press(h.Window, Key.B);
        Assert.True(vm.LiveControl.IsBlack);
        Assert.Equal("Chorus", vm.Live.CurrentSlide!.Label);

        var chips = Control<ItemsControl>(h.Window, "SectionKeys");
        Assert.True(chips.IsVisible);
        Assert.Equal(4, chips.ItemCount);
        var bridge = chips.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "B"));
        bridge.Command!.Execute(bridge.CommandParameter);
        Assert.Equal("Bridge", vm.Live.CurrentSlide!.Label);
    });

    [Fact]
    public Task The_window_starts_on_its_data_folder_and_finds_the_songs() => UI.Run(async () =>
    {
        await using var h = await Harness.OpenAsync();
        Assert.False(Control<Panel>(h.Window, "Loading").IsVisible);
        Assert.True(Control<Control>(h.Window, "Root").IsVisible);
        Assert.Equal(2, h.Vm.Library.Results.Count);
        Assert.Same(Control<TextBox>(h.Window, "SearchBox"), Focused(h.Window));
    });

    [Fact]
    public Task A_data_folder_that_cannot_be_used_is_reported() => UI.Run(async () =>
    {
        var file = Path.GetTempFileName();
        try
        {
            // A file where the data folder should be: the folders cannot be made.
            var window = new MainWindow { DataPaths = new AppPaths(file) };
            window.Show();
            var text = Control<TextBlock>(window, "LoadingText");
            await UI.WaitFor(() => text.Text?.StartsWith("Cantibeam could not start:", StringComparison.Ordinal) == true, what: "the start-up error");
            Assert.Null(window.DataContext);
            window.Close();
            Assert.False(window.IsVisible);
        }
        finally
        {
            File.Delete(file);
        }
    });

    [Fact]
    public void The_about_box_points_at_Cantibeam_not_Quelea() =>
        Assert.Equal("https://github.com/dib0/Cantibeam", MainWindow.RepositoryUrl);

    [Theory]
    [InlineData(1920, 1040, 1500, 900, 900, 540, false)] // Full HD: the designed size.
    [InlineData(1366, 728, 1366, 728, 900, 540, true)] // A 1366x768 laptop: maximised.
    [InlineData(1093, 582, 1093, 582, 900, 540, true)] // The same laptop at 125%: still fits.
    [InlineData(800, 500, 800, 500, 800, 500, true)] // Smaller than the minimum: the minimum shrinks too.
    public void The_window_fits_small_screens(double availableWidth, double availableHeight, double width, double height, double minWidth, double minHeight, bool maximised)
    {
        var (size, minimum, maximise) = MainWindow.InitialSize(new Size(availableWidth, availableHeight), new Size(1500, 900), new Size(900, 540));
        Assert.Equal(new Size(width, height), size);
        Assert.Equal(new Size(minWidth, minHeight), minimum);
        Assert.Equal(maximised, maximise);
    }

    [Fact]
    public Task A_schedule_passed_on_the_command_line_is_opened() => UI.Run(async () =>
    {
        var dir = Directory.CreateTempSubdirectory("cantibeam-args-").FullName;
        try
        {
            var schedule = Path.Combine(dir, "service" + ScheduleFile.Extension);
            var s = new Schedule();
            s.Items.Add(new TextItem("Welcome", "Good morning everyone"));
            await ScheduleFile.SaveAsync(s, schedule, false, TestContext.Current.CancellationToken);

            await using var h = await Harness.OpenAsync(args: ["--flag", schedule, Path.Combine(dir, "other.qsch")]);
            await UI.WaitFor(() => h.Vm.ScheduleItems.Count == 1, what: "the schedule from the command line");
            Assert.Equal("Welcome", h.Vm.ScheduleItems[0].Title);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    });

    [Fact]
    public Task Starting_Cantibeam_again_with_a_schedule_asks_before_replacing_unsaved_work() => UI.Run(async () =>
    {
        await using var h = await Harness.OpenAsync();
        var vm = h.Vm;
        vm.InsertItem(new TextItem("Unsaved", "words"), 0);
        var saved = new Schedule();
        saved.Items.Add(new TextItem("Welcome", "Good morning everyone"));
        var path = h.Scratch("next" + ScheduleFile.Extension);
        await ScheduleFile.SaveAsync(saved, path, false, TestContext.Current.CancellationToken);
        h.Window.WindowState = WindowState.Minimized;

        // Cancel keeps the schedule that is in use.
        var opening = h.Window.OnStartedAgainAsync([path]);
        Assert.Equal(WindowState.Normal, h.Window.WindowState);
        Find.Click(await Find.Dialog<MessageWindow>(h.Window), "Cancel");
        await opening;
        Assert.Equal("Unsaved", Assert.Single(vm.ScheduleItems).Title);

        opening = h.Window.OnStartedAgainAsync([path]);
        Find.Click(await Find.Dialog<MessageWindow>(h.Window), "Don't save");
        await opening;
        Assert.Equal("Welcome", Assert.Single(vm.ScheduleItems).Title);

        // Without a file it only comes to the front.
        await h.Window.OnStartedAgainAsync([]);
        Assert.Equal("Welcome", Assert.Single(vm.ScheduleItems).Title);
    });

    [Fact]
    public Task Keyboard_shortcuts_drive_the_library_schedule_and_live_output() => UI.Run(async () =>
    {
        await using var h = await Harness.OpenAsync();
        var vm = h.Vm;
        var search = Control<TextBox>(h.Window, "SearchBox");
        var songs = Control<ListBox>(h.Window, "SongList");
        var schedule = Control<ListBox>(h.Window, "ScheduleList");
        var tabs = Control<TabControl>(h.Window, "LibraryTabs");

        // Enter in the search box adds the selected song; Down moves to the list.
        vm.Library.SelectedSong = vm.Library.Results[0];
        search.Focus();
        Press(h.Window, Key.Enter);
        await UI.WaitFor(() => vm.ScheduleItems.Count == 1, what: "the song added with Enter in the search box");
        Press(h.Window, Key.Down);
        Assert.Same(songs.ContainerFromIndex(0), Focused(h.Window));
        Press(h.Window, Key.Enter);
        await UI.WaitFor(() => vm.ScheduleItems.Count == 2, what: "the song added with Enter in the list");
        songs.RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent, null!));
        await UI.WaitFor(() => vm.ScheduleItems.Count == 3, what: "the double-tapped song");

        // In the schedule: Enter goes live, Alt+Up/Down move, Delete removes.
        // A ListBox cannot take focus; a clicked item can, and its keys bubble up to the list.
        vm.SelectedScheduleItem = vm.ScheduleItems[2];
        UI.Pump();
        schedule.ContainerFromIndex(2)!.Focus();
        UI.Pump();
        var moving = vm.ScheduleItems[2];
        Press(h.Window, Key.Up, RawInputModifiers.Alt);
        Assert.Same(moving, vm.ScheduleItems[1]);
        Assert.Same(moving, (Focused(h.Window) as Control)?.DataContext); // Still focused, so it can move again.
        Press(h.Window, Key.Down, RawInputModifiers.Alt);
        Assert.Same(moving, vm.ScheduleItems[2]);
        Press(h.Window, Key.Enter);
        Assert.Equal(moving.Title, vm.Live.Item?.Title);
        schedule.RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent, null!));
        Control<ListBox>(h.Window, "PreviewList").RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent, null!));

        // In the schedule Escape and Space leave the live screen alone; B (sent by clickers) still blacks out.
        Press(h.Window, Key.Escape);
        Assert.NotNull(vm.Live.Item);
        var before = vm.Live.SelectedIndex;
        Press(h.Window, Key.Space);
        Assert.Equal(before, vm.Live.SelectedIndex);
        Press(h.Window, Key.B);
        Assert.True(vm.LiveControl.IsBlack);
        Press(h.Window, Key.B);
        Assert.False(vm.LiveControl.IsBlack);

        // In the Live panel: B and period black out, Space moves on, Escape clears and Ctrl+Z puts it back.
        Control<ListBox>(h.Window, "LiveList").ContainerFromIndex(0)!.Focus();
        UI.Pump();
        Press(h.Window, Key.B);
        Assert.True(vm.LiveControl.IsBlack);
        Press(h.Window, Key.OemPeriod);
        Assert.False(vm.LiveControl.IsBlack);
        var slide = vm.Live.SelectedIndex;
        Press(h.Window, Key.Space);
        Assert.Equal(slide + 1, vm.Live.SelectedIndex);
        Press(h.Window, Key.Escape);
        Assert.Null(vm.Live.Item);
        Press(h.Window, Key.Z, RawInputModifiers.Control);
        Assert.Same(moving, vm.Live.Item);
        Assert.Equal(slide + 1, vm.Live.SelectedIndex);
        Press(h.Window, Key.Escape);
        Assert.Null(vm.Live.Item);

        // Ctrl+B works anywhere; Ctrl+Shift+P is the projector, Ctrl+P prints.
        schedule.ContainerFromIndex(0)!.Focus();
        Press(h.Window, Key.B, RawInputModifiers.Control);
        Assert.True(vm.LiveControl.IsBlack);
        Press(h.Window, Key.B, RawInputModifiers.Control);
        Assert.False(vm.LiveControl.IsBlack);
        var projectorOpen = vm.IsProjectorOpen;
        Press(h.Window, Key.P, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.NotEqual(projectorOpen, vm.IsProjectorOpen);
        Press(h.Window, Key.P, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Equal(projectorOpen, vm.IsProjectorOpen);
        vm.SelectedScheduleItem = moving;
        UI.Pump();
        schedule.ContainerFromIndex(2)!.Focus();

        Press(h.Window, Key.Delete);
        Assert.Equal(2, vm.ScheduleItems.Count);
        Assert.DoesNotContain(moving, vm.ScheduleItems);

        // Ctrl+F searches where the user is.
        Press(h.Window, Key.F, RawInputModifiers.Control);
        Assert.Same(search, Focused(h.Window));
        Press(h.Window, Key.B); // In a text box: typing, not black.
        Assert.False(vm.LiveControl.IsBlack);
        tabs.SelectedIndex = 1;
        UI.Pump();
        var reference = Control<TextBox>(h.Window, "BibleReferenceBox");
        schedule.ContainerFromIndex(0)!.Focus();
        Press(h.Window, Key.F, RawInputModifiers.Control);
        Assert.Same(reference, Focused(h.Window));
        Press(h.Window, Key.Enter); // No Bible here: nothing to add.
        Assert.Equal(2, vm.ScheduleItems.Count);
        tabs.SelectedIndex = 2;
        UI.Pump();
        schedule.ContainerFromIndex(0)!.Focus();
        Press(h.Window, Key.F, RawInputModifiers.Control);
        Assert.Equal(0, tabs.SelectedIndex);
        Assert.Same(search, Focused(h.Window));
        Press(h.Window, Key.A);
    });

    /// <summary>
    /// Opens every window the menus open, shows each tab, empties and refills every list and drop-down, removes
    /// rows and closes the window, while watching for crashes in Cantibeam's own code: a binding that writes null
    /// into a property the code then uses, or a cast that does not hold.
    /// </summary>
    [Fact]
    public Task Every_window_survives_its_lists_being_emptied_and_closing() => UI.Run(async () =>
    {
        await using var h = await Harness.OpenAsync();
        h.Vm.Library.SelectedSong = h.Vm.Library.Results.FirstOrDefault();
        h.Vm.InsertItem(new SongItem(new Core.Songs.Song { Title = "Song", Lyrics = "Verse 1\nOne" }), 0);
        UI.Pump();
        var problems = new List<string>();
        var current = "the main window";
        void OnException(object? sender, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs e)
        {
            if (e.Exception is NullReferenceException or InvalidCastException or ArgumentNullException or IndexOutOfRangeException or ArgumentOutOfRangeException
                && Avalonia.Threading.Dispatcher.UIThread.CheckAccess()
                && e.Exception.TargetSite?.DeclaringType?.Assembly.GetName().Name?.StartsWith("Cantibeam", StringComparison.Ordinal) == true)
            {
                lock (problems)
                {
                    problems.Add($"{current}: {e.Exception.GetType().Name} in {e.Exception.TargetSite.DeclaringType!.Name}.{e.Exception.TargetSite.Name}");
                }
            }
        }

        AppDomain.CurrentDomain.FirstChanceException += OnException;
        try
        {
            Stress(h.Window);
            string[] menus = ["_New song...", "_Edit song...", "N_otices...", "_Check before the service...", "_Rehearse the service...", "_Themes...", "_Portal...", "_Options...",
                "_Statistics...", "Song usage and _CCLI report...", "Import songs from _other programs...",
                "_Restore backup...", "_Print song sheet...", "New schedule from _template...", "_Keyboard shortcuts",
                "Add announcement...", "Add countdown...", "Edit item"];
            foreach (var menu in menus)
            {
                current = menu;
                var before = h.Window.OwnedWindows.Where(w => w.IsVisible).ToList();
                // The schedule's add menu and context menu are flyouts, outside the window until opened: run their commands.
                switch (menu)
                {
                    case "Add announcement...":
                        h.Vm.AddAnnouncementCommand.Execute(null);
                        break;
                    case "Add countdown...":
                        h.Vm.AddCountdownCommand.Execute(null);
                        break;
                    case "Edit item":
                        h.Vm.SelectedScheduleItem = h.Vm.ScheduleItems.OfType<SongItem>().First();
                        h.Vm.EditScheduleItemCommand.Execute(null);
                        break;
                    default:
                        Find.ClickMenu(h.Window, menu);
                        break;
                }

                UI.Pump();
                try
                {
                    await UI.WaitFor(() => h.Window.OwnedWindows.Any(w => w.IsVisible && !before.Contains(w)), 5000, menu);
                }
                catch (TimeoutException)
                {
                    problems.Add($"{menu}: no window opened");
                    continue;
                }

                var window = h.Window.OwnedWindows.Last(w => w.IsVisible && !before.Contains(w));
                current = $"{menu} ({window.GetType().Name})";
                if (window.DataContext is OptionsViewModel options)
                {
                    // MIDI rows come and go while the window is open.
                    options.AddMidiRowCommand.Execute(null);
                    options.AddMidiRowCommand.Execute(null);
                    UI.Pump();
                    options.RemoveMidiRowCommand.Execute(options.MidiRows[0]);
                    UI.Pump();
                }

                Stress(window);
                window.Close();
                UI.Pump();
                foreach (var question in h.Window.OwnedWindows.Concat(window.OwnedWindows).OfType<MessageWindow>().Where(w => w.IsVisible).ToList())
                {
                    question.GetVisualDescendants().OfType<Button>().First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    UI.Pump();
                }

                await UI.WaitFor(() => !window.IsVisible, 5000, "closing " + current);
                UI.Pump();
            }
        }
        finally
        {
            AppDomain.CurrentDomain.FirstChanceException -= OnException;
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems.Distinct()));
    });

    [Fact]
    public Task A_rehearsal_goes_through_the_service_on_this_screen_and_reports() => UI.Run(async () =>
    {
        await using var h = await Harness.OpenAsync();
        h.Vm.InsertItem(new TextItem("Welcome", "Good morning\n\nPlease sit down"), 0);
        h.Vm.InsertItem(new TextItem("Long", string.Join("\n", Enumerable.Range(1, 80).Select(i => $"Line {i} of a very long notice"))), 1);
        h.Vm.InsertItem(new SongItem(new Core.Songs.Song { Title = "New song", Lyrics = "Verse 1\nOne" }), 2);
        UI.Pump();
        Find.ClickMenu(h.Window, "_Rehearse the service...");
        var window = await Find.Dialog<RehearsalWindow>(h.Window);
        var vm = (RehearsalViewModel)window.DataContext!;
        Assert.Equal("Welcome", vm.Current?.Title);

        // The keys go through the slides as a clicker does.
        void Press(Key key) => window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });
        Press(Key.Right);
        Assert.Equal(1, vm.SlideIndex);
        Press(Key.Left);
        Assert.Equal(0, vm.SlideIndex);
        Press(Key.Space);
        Press(Key.PageDown);
        Assert.Equal("Long", vm.Current?.Title);
        Press(Key.A);
        Find.Named<ListBox>(window, "RehearsalItems").SelectedItem = vm.Items[2];
        UI.Pump();
        Assert.Equal("New song", vm.Current?.Title);

        // The projector was never used.
        Assert.Null(h.Vm.Live.Item);

        Find.Button(window, "Finish and report").Command!.Execute(null);
        await UI.WaitFor(() => vm.ReportText.Length > 0, what: "the report");
        Assert.Contains(vm.Findings, f => f.Message.StartsWith("Long: the text of 1 does not fit", StringComparison.Ordinal));
        Assert.Contains(vm.Findings, f => f.Message == "New song: has no CCLI song number, so it is not counted in the CCLI report.");
        Press(Key.Right);
        Assert.Equal("New song", vm.Current?.Title);
        Find.Click(window, "Copy the report");

        // Going to an item selects it in the schedule.
        vm.SelectedFinding = vm.Findings.First(f => f.Item?.Title == "Long");
        Find.Button(window, "Go to the item").Command!.Execute(null);
        await UI.WaitFor(() => !window.IsVisible, what: "the rehearsal to close");
        await UI.WaitFor(() => h.Vm.SelectedScheduleItem?.Title == "Long", what: "the item to be selected");
    });

    [Fact]
    public Task The_preview_and_live_buttons_never_cover_their_titles() => UI.Run(async () =>
    {
        await using var h = await Harness.OpenAsync();
        int[] widths = [1920, 1500, 1200, 900];
        foreach (var width in widths)
        {
            h.Window.Width = width;
            await Task.Delay(100, TestContext.Current.CancellationToken);
            UI.Pump();
            foreach (var (title, buttons) in new[] { ("PreviewTitle", "PreviewButtons"), ("LiveTitle", "LiveButtons") })
            {
                var titleBox = Control<StackPanel>(h.Window, title);
                var titleBounds = new Rect(titleBox.TranslatePoint(default, h.Window)!.Value, titleBox.Bounds.Size);
                foreach (var button in Control<WrapPanel>(h.Window, buttons).Children.Where(c => c.IsVisible))
                {
                    var bounds = new Rect(button.TranslatePoint(default, h.Window)!.Value, button.Bounds.Size);
                    Assert.False(bounds.Intersects(titleBounds), $"At {width} px a button covers {title}.");
                }
            }
        }

        // Wide enough: the buttons stay on the title's row.
        h.Window.Width = 1920;
        await Task.Delay(100, TestContext.Current.CancellationToken);
        UI.Pump();
        Assert.Equal(0, Grid.GetRow(Control<WrapPanel>(h.Window, "LiveButtons")));
    });

    /// <summary>Shows every tab and, on each, empties and restores every list, drop-down and row list.</summary>
    private static void Stress(Window window)
    {
        UI.Pump();
        var tabs = window.GetVisualDescendants().OfType<TabControl>().ToList();
        if (tabs.Count == 0)
        {
            StressLists(window);
            return;
        }

        foreach (var tab in tabs)
        {
            for (var i = 0; i < tab.ItemCount; i++)
            {
                tab.SelectedIndex = i;
                UI.Pump();
                StressLists(window);
            }
        }
    }

    private static void StressLists(Window window)
    {
        foreach (var box in window.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.SelectingItemsControl>().Where(c => c is ComboBox or ListBox && c.IsEffectivelyVisible).ToList())
        {
            var selected = box.SelectedItem;
            box.SelectedItem = null;
            UI.Pump();
            box.SelectedItem = selected;
            UI.Pump();
        }

        // Rows of an ItemsControl are taken out of the window when its list is replaced.
        foreach (var rows in window.GetVisualDescendants().OfType<ItemsControl>().Where(c => c.GetType() == typeof(ItemsControl) && c.IsEffectivelyVisible).ToList())
        {
            var source = rows.ItemsSource;
            rows.ItemsSource = null;
            UI.Pump();
            rows.ItemsSource = source;
            UI.Pump();
        }
    }

    [Fact]
    public Task Shortcuts_set_in_Options_replace_the_default_ones() => UI.Run(async () =>
    {
        await using var h = await Harness.OpenAsync();
        var vm = h.Vm;
        var black = Find.MenuItem(h.Window, "_Black screen");
        Assert.Equal("Ctrl+B", black.InputGesture?.ToString());

        Find.ClickMenu(h.Window, "_Options...");
        await UI.WaitFor(() => h.Window.OwnedWindows.OfType<OptionsWindow>().Any(w => w.IsVisible), what: "Options");
        var options = h.Window.OwnedWindows.OfType<OptionsWindow>().Single();
        Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(options).OfType<TabItem>().Single(t => t.Header as string == "Shortcuts").IsSelected = true;
        UI.Pump();
        var box = options.GetVisualDescendants().OfType<TextBox>().First(t => t.DataContext is Cantibeam.App.ViewModels.ShortcutRow { Action.Id: "black" });
        box.Focus();
        UI.Pump();
        Press(options, Key.F9);
        Press(options, Key.Back); // removes it
        Assert.Equal(string.Empty, ((Cantibeam.App.ViewModels.ShortcutRow)box.DataContext!).Gestures);
        Press(options, Key.F9);
        Assert.Equal("F9", ((Cantibeam.App.ViewModels.ShortcutRow)box.DataContext!).Gestures);
        Find.Click(options, "OK");
        await UI.WaitFor(() => !options.IsVisible && black.InputGesture?.ToString() == "F9", what: "the new shortcut");

        Press(h.Window, Key.B, RawInputModifiers.Control);
        Assert.False(vm.LiveControl.IsBlack);
        Press(h.Window, Key.F9);
        Assert.True(vm.LiveControl.IsBlack);
        Press(h.Window, Key.F9);
        Assert.False(vm.LiveControl.IsBlack);
    });

    [Fact]
    public Task Media_files_are_added_from_the_media_tab() => UI.Run(async () =>
    {
        await using var h = await Harness.OpenAsync();
        var vm = h.Vm;
        Directory.CreateDirectory(vm.MediaDirectory);
        TestFiles.Png(Path.Combine(vm.MediaDirectory, "picture.png"));
        var tabs = Control<TabControl>(h.Window, "LibraryTabs");
        tabs.SelectedIndex = 2;
        await UI.WaitFor(() => vm.MediaFiles.Count == 1, what: "the media list");
        var media = Control<ListBox>(h.Window, "MediaList");
        var item = (Control)media.ContainerFromIndex(0)!;
        media.SelectedIndex = -1;
        item.Focus();
        Press(h.Window, Key.Enter); // Nothing selected yet.
        Assert.Empty(vm.ScheduleItems);
        // Selecting a file keeps it selected (the list is not read again on every click).
        media.SelectedIndex = 0;
        await Task.Delay(200, TestContext.Current.CancellationToken);
        UI.Pump();
        Assert.Equal(0, media.SelectedIndex);
        Press(h.Window, Key.Enter);
        Assert.Single(vm.ScheduleItems);
        media.RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent, null!));
        Assert.Equal(2, vm.ScheduleItems.Count);
        Press(h.Window, Key.A);

        // Shift+Enter shows it live at once; the picture has a small preview in the list.
        Press(h.Window, Key.Enter, RawInputModifiers.Shift);
        Assert.Equal(3, vm.ScheduleItems.Count);
        Assert.NotNull(vm.Live.Item);
        Assert.NotNull(Cantibeam.App.Views.Converters.MediaThumbnail.Convert(vm.MediaFiles[0], typeof(object), null, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Null(Cantibeam.App.Views.Converters.MediaThumbnail.Convert(new MediaFile("x.png", "x.png", ".", Cantibeam.Core.Schedules.ScheduleItemKind.Image), typeof(object), null, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Null(Cantibeam.App.Views.Converters.MediaThumbnail.Convert(new MediaFile("x.mp4", "x.mp4", ".", Cantibeam.Core.Schedules.ScheduleItemKind.Video), typeof(object), null, System.Globalization.CultureInfo.InvariantCulture));

        // The headless platform opens nothing.
        Find.Click(h.Window, "Open the media folder");
    });

    [Fact]
    public Task Files_dropped_on_the_schedule_are_added_and_schedules_opened() => UI.Run(async () =>
    {
        await using var h = await Harness.OpenAsync();
        var vm = h.Vm;
        var list = Control<ListBox>(h.Window, "ScheduleList");
        var picture = TestFiles.Png(h.Scratch("drop.png"));
        var text = h.Scratch("notes.txt");
        await File.WriteAllTextAsync(text, "not media", TestContext.Current.CancellationToken);
        var point = list.TranslatePoint(new Point(20, 20), h.Window)!.Value;

        async Task<DataTransfer> FilesAsync(params string[] paths)
        {
            var data = new DataTransfer();
            foreach (var path in paths)
            {
                var file = await h.Window.StorageProvider.TryGetFileFromPathAsync(path);
                data.Add(DataTransferItem.CreateFile(file!));
            }

            return data;
        }

        void Drop(IDataTransfer data, Point at)
        {
            h.Window.DragDrop(at, RawDragEventType.DragEnter, data, DragDropEffects.Copy, RawInputModifiers.None);
            h.Window.DragDrop(at, RawDragEventType.DragOver, data, DragDropEffects.Copy, RawInputModifiers.None);
            h.Window.DragDrop(at, RawDragEventType.Drop, data, DragDropEffects.Copy, RawInputModifiers.None);
            UI.Pump();
        }

        Drop(await FilesAsync(picture, text, picture), point);
        await UI.WaitFor(() => vm.ScheduleItems.Count == 2, what: "the dropped pictures");
        Assert.All(vm.ScheduleItems, i => Assert.IsType<ImageItem>(i));

        // Above the first item: inserted before it.
        var first = list.ContainerFromIndex(0)!;
        Drop(await FilesAsync(picture), first.TranslatePoint(new Point(10, 2), h.Window)!.Value);
        await UI.WaitFor(() => vm.ScheduleItems.Count == 3, what: "the inserted picture");

        // Dragging something else over the list shows no drop.
        var other = new DataTransfer();
        other.Add(DataTransferItem.CreateText("just text"));
        h.Window.DragDrop(point, RawDragEventType.DragOver, other, DragDropEffects.Copy, RawInputModifiers.None);
        h.Window.DragDrop(point, RawDragEventType.DragLeave, other, DragDropEffects.Copy, RawInputModifiers.None);
        Drop(other, point);
        Assert.Equal(3, vm.ScheduleItems.Count);

        // A dropped schedule replaces this one once the unsaved changes may go.
        var saved = new Schedule();
        saved.Items.Add(new TextItem("Welcome", "Good morning everyone"));
        var path = h.Scratch("other" + ScheduleFile.Extension);
        await ScheduleFile.SaveAsync(saved, path, false, TestContext.Current.CancellationToken);
        Drop(await FilesAsync(path), point);
        var question = await Find.Dialog<MessageWindow>(h.Window);
        Find.Click(question, "Cancel");
        Assert.Equal(3, vm.ScheduleItems.Count);
        Drop(await FilesAsync(path), point);
        Find.Click(await Find.Dialog<MessageWindow>(h.Window), "Don't save");
        await UI.WaitFor(() => vm.ScheduleItems.Count == 1, what: "the dropped schedule");
    });

    [Fact]
    public Task Help_menus_open_their_windows_and_Exit_closes() => UI.Run(async () =>
    {
        await using var h = await Harness.OpenAsync();
        Find.ClickMenu(h.Window, "_Keyboard shortcuts");
        var shortcuts = await Find.Dialog<ShortcutsWindow>(h.Window);
        Assert.Contains(shortcuts.Find<ItemsControl>("Rows")!.Items.OfType<ShortcutLine>(), r => r.Keys == "Ctrl+F" && r.Action == "Search songs");
        Find.Click(shortcuts, "Close");
        Assert.False(shortcuts.IsVisible);

        Find.ClickMenu(h.Window, "_About Cantibeam");
        var about = await Find.Dialog<MessageWindow>(h.Window);
        Assert.Equal("About Cantibeam", about.Title);
        Find.Click(about, "OK");

        // Unsaved changes: Exit asks first, and Cancel keeps the window.
        h.Vm.Library.SelectedSong = h.Vm.Library.Results[0];
        await h.Vm.AddSelectedSongCommand.ExecuteAsync(null);
        Find.ClickMenu(h.Window, "E_xit");
        Find.Click(await Find.Dialog<MessageWindow>(h.Window), "Cancel");
        Assert.True(h.Window.IsVisible);

        Find.ClickMenu(h.Window, "E_xit");
        Find.Click(await Find.Dialog<MessageWindow>(h.Window), "Don't save");
        await UI.WaitFor(() => !h.Window.IsVisible, what: "the window to close");
    });

    [Fact]
    public Task A_presenter_steps_through_a_live_presentation_wherever_the_focus_is() => UI.Run(async () =>
    {
        await using var h = await Harness.OpenAsync();
        var vm = h.Vm;
        vm.InsertItem(new PresentationItem("sermon.pptx") { Pages = ["001-1.png", "001-2.png", "002.png", "003.png", "004.png"] }, 0);
        vm.InsertItem(new TextItem("Welcome", "One\n\nTwo\n\nThree"), 1);
        vm.SelectedScheduleItem = vm.ScheduleItems[0];
        vm.GoLiveCommand.Execute(null);
        UI.Pump();

        // In a list, where the arrows and Page Down would move the selection.
        Control<ListBox>(h.Window, "ScheduleList").ContainerFromIndex(0)!.Focus();
        Press(h.Window, Key.Right);
        Press(h.Window, Key.PageDown);
        Assert.Equal(2, vm.Live.SelectedIndex);
        Press(h.Window, Key.Left);
        Assert.Equal(1, vm.Live.SelectedIndex);
        Assert.Same(vm.ScheduleItems[0], vm.SelectedScheduleItem);

        // In a text box the arrows stay with the text; Page Down does not.
        Control<TextBox>(h.Window, "SearchBox").Focus();
        Press(h.Window, Key.Right);
        Assert.Equal(1, vm.Live.SelectedIndex);
        Press(h.Window, Key.PageDown);
        Assert.Equal(2, vm.Live.SelectedIndex);

        // In a dialog opened from the main window, and in the projector window.
        var dialog = new Window { Content = new TextBox() };
        dialog.Show(h.Window);
        Press(dialog, Key.PageUp);
        Assert.Equal(1, vm.Live.SelectedIndex);
        Press(dialog, Key.Right);
        Assert.Equal(1, vm.Live.SelectedIndex);
        var projector = new ProjectorWindow(stage: false) { DataContext = vm };
        projector.Show();
        projector.Activate(); // It opens without taking the focus.
        UI.Pump();
        Press(projector, Key.Right);
        Assert.Equal(2, vm.Live.SelectedIndex);
        Press(projector, Key.OemPeriod);
        Assert.True(vm.LiveControl.IsBlack);
        Press(projector, Key.OemPeriod);

        // A window that is not Cantibeam's main window's is left alone.
        var other = new Window();
        other.Show();
        other.Activate();
        UI.Pump();
        Assert.True(other.IsActive);
        Press(other, Key.PageDown);
        Assert.Equal(2, vm.Live.SelectedIndex);

        // With something else live, the arrows and the dialogs keep their own meaning; the projector window still steps.
        vm.SelectedScheduleItem = vm.ScheduleItems[1];
        vm.GoLiveCommand.Execute(null);
        UI.Pump();
        dialog.Activate();
        Press(dialog, Key.PageDown);
        h.Window.Activate();
        Control<ListBox>(h.Window, "ScheduleList").ContainerFromIndex(1)!.Focus();
        Press(h.Window, Key.Right);
        Assert.Equal(0, vm.Live.SelectedIndex);
        projector.Activate();
        Press(projector, Key.PageDown);
        Assert.Equal(1, vm.Live.SelectedIndex);
        other.Close();
        projector.Close();
        dialog.Close();
    });

    [Fact]
    public Task The_projector_and_stage_windows_open_and_close_with_the_main_window() => UI.Run(async () =>
    {
        await using var h = await Harness.OpenAsync();
        var vm = h.Vm;
        vm.ToggleProjectorCommand.Execute(null);
        UI.Pump();
        Assert.True(vm.IsProjectorOpen);
        Assert.True(GetProjector(h.Window).IsProjectorOpen);

        // Re-applying the screen settings re-opens what was open; NDI is not installed in a test run.
        var services = (AppServices)typeof(MainWindow).GetField("_services", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(h.Window)!;
        // With NDI installed this would announce a source on the network, so then NDI stays off.
        services.Settings.NdiEnabled = !NdiInstalled();
        services.Settings.NdiName = "Test";
        vm.AttachProjector(GetProjector(h.Window));
        GetProjector(h.Window).ApplyScreenSettings();
        Assert.True(GetProjector(h.Window).IsProjectorOpen);
        if (services.Settings.NdiEnabled)
        {
            Assert.StartsWith("The NDI runtime was not found.", vm.StatusText, StringComparison.Ordinal);
            Assert.Equal(string.Empty, vm.NdiStatus);
        }

        services.Settings.NdiEnabled = false;
        GetProjector(h.Window).ApplyNdiSettings();
        Assert.Equal(string.Empty, vm.NdiStatus);

        // The same NDI name again changes nothing.
        GetProjector(h.Window).ApplyNdiSettings();

        vm.ToggleProjectorCommand.Execute(null);
        UI.Pump();
        Assert.False(vm.IsProjectorOpen);

        // A chosen screen is used full screen; "None" shows nothing.
        services.Settings.ProjectorScreen = 0;
        GetProjector(h.Window).ShowProjector();
        Assert.True(GetProjector(h.Window).IsProjectorOpen);
        GetProjector(h.Window).HideProjector();
        services.Settings.ProjectorScreen = -2;
        GetProjector(h.Window).ShowProjector();
        Assert.False(GetProjector(h.Window).IsProjectorOpen);
        services.Settings.ProjectorScreen = -1;
        vm.ToggleProjectorCommand.Execute(null);
        UI.Pump();
        Assert.True(vm.IsProjectorOpen);

        // Output 2 opens on its own screen with its own look, and goes when it is set to None.
        ProjectorWindow? Output2() => (ProjectorWindow?)typeof(ProjectorHost).GetField("_output2", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(GetProjector(h.Window));
        services.Settings.Output2Screen = 0;
        services.Settings.Output2ThemeName = "Lower Third";
        vm.Output2.Refresh();
        GetProjector(h.Window).ApplyScreenSettings();
        UI.Pump();
        var output2 = Output2();
        Assert.NotNull(output2);
        Assert.True(output2.IsOutput2);
        Assert.False(output2.IsStage);
        Assert.Equal("Lower Third", output2.FindControl<Cantibeam.App.Controls.SlideView>("View")!.SlideTheme?.Name);
        GetProjector(h.Window).HideProjector();
        Assert.False(output2.IsVisible);
        services.Settings.Output2Screen = -2;
        GetProjector(h.Window).ShowProjector();
        Assert.Null(Output2());
        output2 = null;
        services.Settings.Output2Screen = 0;
        GetProjector(h.Window).ShowProjector();
        Output2()!.Close();
        Assert.Null(Output2());
    });

    /// <summary>What the lists put on the clipboard when an entry is dragged with the mouse (private to the window).</summary>
    private static DataTransfer InternalDrag(object payload)
    {
        const System.Reflection.BindingFlags Private = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
        var format = typeof(MainWindow).GetField("DragFormat", Private)!.GetValue(null)!;
        var dragType = typeof(MainWindow).GetNestedType("LibraryDrag", System.Reflection.BindingFlags.NonPublic)!;
        var create = typeof(DataTransferItem).GetMethods().Single(m => m.Name == nameof(DataTransferItem.Create) && m.IsGenericMethodDefinition && m.GetParameters() is [var f, var v] && f.ParameterType.IsGenericType && f.ParameterType.GetGenericTypeDefinition() == typeof(DataFormat<>) && v.ParameterType.IsGenericParameter).MakeGenericMethod(dragType);
        var data = new DataTransfer();
        data.Add((DataTransferItem)create.Invoke(null, [format, Activator.CreateInstance(dragType, payload)])!);
        return data;
    }

    [Fact]
    public Task Right_clicking_a_song_or_schedule_item_selects_it_and_offers_its_commands() => UI.Run(async () =>
    {
        await using var h = await Harness.OpenAsync();
        var vm = h.Vm;
        var songs = Control<ListBox>(h.Window, "SongList");
        var schedule = Control<ListBox>(h.Window, "ScheduleList");

        void RightClick(Control item)
        {
            var at = item.TranslatePoint(new Point(10, 5), h.Window)!.Value;
            h.Window.MouseDown(at, MouseButton.Right);
            h.Window.MouseUp(at, MouseButton.Right);
            UI.Pump();
        }

        MenuItem Item(ListBox list, string header) =>
            list.ContextMenu!.Items.OfType<MenuItem>().Single(m => Equals(m.Header, header));

        // The second song, not the selected first one, is added.
        RightClick((Control)songs.ContainerFromIndex(1)!);
        Assert.Equal("Be Thou My Vision", vm.Library.SelectedSong?.Title);
        var add = Item(songs, Loc.T("Add to schedule"));
        Assert.True(add.Command!.CanExecute(add.CommandParameter));
        add.Command.Execute(add.CommandParameter);
        await UI.WaitFor(() => vm.ScheduleItems.Count == 1, what: "the song from the menu");
        Assert.Equal(6, songs.ContextMenu!.Items.Count);

        vm.InsertItem(new TextItem("Welcome", "Good morning"), 1);
        RightClick((Control)schedule.ContainerFromIndex(0)!);
        Assert.Equal("Be Thou My Vision", vm.SelectedScheduleItem?.Title);
        Item(schedule, Loc.T("Move down")).Command!.Execute(null);
        Assert.Equal("Welcome", vm.ScheduleItems[0].Title);
        RightClick((Control)schedule.ContainerFromIndex(0)!);
        Item(schedule, Loc.T("Remove from schedule")).Command!.Execute(null);
        Assert.Equal(["Be Thou My Vision"], vm.ScheduleItems.Select(i => i.Title));
        Assert.Equal(Loc.F("_Undo: {0}", Loc.F("Remove “{0}”", "Welcome")), schedule.ContextMenu!.Items.OfType<MenuItem>().Last().Header);
    });

    [Fact]
    public Task The_selected_library_song_is_shown_below_the_list() => UI.Run(async () =>
    {
        await using var h = await Harness.OpenAsync();
        var box = Control<Border>(h.Window, "SongPreviewBox");
        h.Vm.Library.SelectedSong = null;
        await h.Vm.Library.PreviewLoading;
        UI.Pump();
        Assert.False(box.IsVisible);

        h.Vm.Library.SelectedSong = h.Vm.Library.Results.First(s => s.Title == "Be Thou My Vision");
        await h.Vm.Library.PreviewLoading;
        UI.Pump();
        Assert.True(box.IsEffectivelyVisible);
        Assert.Contains(box.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Be Thou My Vision");
        Assert.Contains(box.GetVisualDescendants().OfType<SelectableTextBlock>(), t => !string.IsNullOrEmpty(t.Text));
    });

    [Fact]
    public Task A_song_translation_is_chosen_in_the_preview_or_the_schedule_menu() => UI.Run(async () =>
    {
        await using var h = await Harness.OpenAsync();
        var vm = h.Vm;
        var box = Control<ComboBox>(h.Window, "TranslationBox");
        var schedule = Control<ListBox>(h.Window, "ScheduleList");
        var song = new Song { Title = "Amazing Grace", Lyrics = string.Join('\n', "Verse 1", "Amazing grace") };
        song.Translations["Nederlands"] = string.Join('\n', "Verse 1", "Genade zo oneindig groot");
        vm.InsertItem(new TextItem("Welcome", "Good morning"), 0);
        vm.InsertItem(new SongItem(song), 1);

        vm.SelectedScheduleItem = vm.ScheduleItems[0];
        UI.Pump();
        Assert.False(box.IsEffectivelyVisible);

        vm.SelectedScheduleItem = vm.ScheduleItems[1];
        UI.Pump();
        Assert.True(box.IsEffectivelyVisible);
        Assert.Equal(Loc.T("No translation"), box.SelectedItem?.ToString());
        box.SelectedIndex = 1;
        UI.Pump();
        Assert.Equal("Nederlands", ((SongItem)vm.ScheduleItems[1]).Translation);
        Assert.Equal(["Genade zo oneindig groot"], vm.Preview.Slides[0].TranslationLines);

        schedule.ContextMenu!.Open(schedule);
        UI.Pump();
        var menu = schedule.ContextMenu.Items.OfType<MenuItem>().Single(m => m.Name == "TranslationMenu");
        Assert.True(menu.IsVisible);
        var choices = menu.Items.OfType<MenuItem>().ToArray();
        Assert.Equal([Loc.T("No translation"), "Nederlands"], choices.Select(c => c.Header));
        Assert.Equal([false, true], choices.Select(c => c.IsChecked));
        choices[0].Command!.Execute(choices[0].CommandParameter);
        schedule.ContextMenu.Close();
        UI.Pump();
        Assert.Null(((SongItem)vm.ScheduleItems[1]).Translation);
        Assert.Equal(0, box.SelectedIndex);
    });

    [Fact]
    public Task A_black_screen_is_signalled_on_the_live_monitor() => UI.Run(async () =>
    {
        await using var h = await Harness.OpenAsync();
        var sign = Control<Border>(h.Window, "BlackSign");
        Assert.False(sign.IsEffectivelyVisible);
        h.Vm.ToggleBlackCommand.Execute(null);
        UI.Pump();
        Assert.True(sign.IsEffectivelyVisible);
        Assert.Contains(sign.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == Loc.T("SCREEN BLACK"));

        h.Vm.ToggleBlackCommand.Execute(null);
        UI.Pump();
        Assert.False(sign.IsEffectivelyVisible);
    });

    [Fact]
    public Task The_pictures_are_made_smaller_with_the_grip_below_them() => UI.Run(async () =>
    {
        await using var h = await Harness.OpenAsync();
        foreach (var name in (ReadOnlySpan<string>)["Preview", "Live"])
        {
            var screen = Control<Border>(h.Window, name + "Screen");
            var grip = Control<Cantibeam.App.Controls.HeightGrip>(h.Window, name + "Grip");
            var full = screen.Bounds.Height;
            var start = grip.TranslatePoint(new Point(grip.Bounds.Width / 2, 6), h.Window)!.Value;
            h.Window.MouseDown(start, MouseButton.Left);
            h.Window.MouseMove(start - new Point(0, 60));
            UI.Pump();
            Assert.Equal(full - 60, screen.Bounds.Height, 1.0);

            // The picture keeps its shape, and the grip stays under the pointer.
            Assert.Equal(16.0 / 9, screen.Bounds.Width / screen.Bounds.Height, 0.1);
            h.Window.MouseMove(start - new Point(0, 30));
            UI.Pump();
            Assert.Equal(full - 30, screen.Bounds.Height, 1.0);
            h.Window.MouseUp(start - new Point(0, 30), MouseButton.Left);
            h.Window.MouseMove(start - new Point(0, 90));
            UI.Pump();
            Assert.Equal(full - 30, screen.Bounds.Height, 1.0);

            grip.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Up });
            UI.Pump();
            Assert.Equal(full - 50, screen.Bounds.Height, 1.0);
            Assert.True(grip.Value > 0);
            Assert.Equal(grip.Value, name == "Live" ? h.Vm.LivePictureHeight : h.Vm.PreviewPictureHeight);

            // Larger than the panel is wide: the full width again, also when the window grows later.
            for (var i = 0; i < 3; i++)
            {
                grip.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down });
                UI.Pump();
            }

            Assert.Equal(0, grip.Value);
            Assert.Equal(full, screen.Bounds.Height, 1.0);
        }
    });

    [Fact]
    public Task Buttons_above_the_live_picture_can_be_left_out() => UI.Run(async () =>
    {
        await using var h = await Harness.OpenAsync();
        var buttons = Control<WrapPanel>(h.Window, "LiveButtons").Children;
        Assert.Equal(LiveButton.All.Select(b => b.Id), buttons.Select(b => b.Tag));
        Assert.Equal(LiveButton.All.Select(b => b.Name), buttons.Select(b => Avalonia.Automation.AutomationProperties.GetName(b)));
        Assert.All(buttons, b => Assert.True(b.IsVisible));

        var services = (AppServices)typeof(MainWindow).GetField("_services", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(h.Window)!;
        var options = new OptionsViewModel(services.Settings, [], ["White on Black"], []);
        options.LiveButtonChoices.Single(b => b.Id == "captions").IsShown = false;
        options.LiveButtonChoices.Single(b => b.Id == "questions").IsShown = false;
        options.Apply();
        var settingsApplied = (EventHandler)typeof(MainWindowViewModel).GetField("SettingsApplied", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(h.Vm)!;
        settingsApplied(h.Vm, EventArgs.Empty);
        UI.Pump();
        Assert.Equal(["captions", "questions"], buttons.Where(b => !b.IsVisible).Select(b => b.Tag));
        Assert.False(new OptionsViewModel(services.Settings, [], ["White on Black"], []).LiveButtonChoices.Single(b => b.Id == "captions").IsShown);
    });

    [Fact]
    public Task The_add_button_offers_every_kind_of_item() => UI.Run(async () =>
    {
        await using var h = await Harness.OpenAsync();
        var button = Control<Button>(h.Window, "AddItemButton");
        Assert.True(button.IsEffectivelyVisible);
        var items = ((MenuFlyout)button.Flyout!).Items.OfType<MenuItem>().ToList();

        // One entry per kind of item, recognised by its icon.
        var icons = items.Select(i => ((PathIcon)i.Icon!).Data).ToHashSet();
        foreach (var type in Core.Schedules.ScheduleItemTypes.All)
        {
            Assert.True(h.Window.TryFindResource(type.Icon, out var icon) && icons.Contains(icon as Avalonia.Media.Geometry), type.Id);
        }

        // Songs and passages are chosen in the library: the entry opens the tab to choose from.
        var tabs = Control<TabControl>(h.Window, "LibraryTabs");
        items[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        UI.Pump();
        Assert.Equal(1, tabs.SelectedIndex);
        Assert.True(Control<TextBox>(h.Window, "BibleReferenceBox").IsFocused);
        items[0].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        UI.Pump();
        Assert.Equal(0, tabs.SelectedIndex);
        Assert.True(Control<TextBox>(h.Window, "SearchBox").IsFocused);

        // The others run their command once the menu is open, here the announcement editor.
        button.Flyout!.ShowAt(button);
        UI.Pump();
        var announcement = items.Single(i => Equals(i.Header, Loc.T("Add announcement...")));
        Assert.Same(h.Vm.AddAnnouncementCommand, announcement.Command);
        button.Flyout.Hide();
    });

    [Fact]
    public Task Entries_dragged_with_the_mouse_land_where_they_are_dropped() => UI.Run(async () =>
    {
        await using var h = await Harness.OpenAsync();
        var vm = h.Vm;
        var list = Control<ListBox>(h.Window, "ScheduleList");
        var songs = Control<ListBox>(h.Window, "SongList");

        // Pressing and moving over a song starts a drag (the headless platform has no drag source, so it ends at once).
        var song = (Control)songs.ContainerFromIndex(0)!;
        var start = song.TranslatePoint(new Point(10, 5), h.Window)!.Value;
        h.Window.MouseDown(start, MouseButton.Left);
        h.Window.MouseMove(start + new Point(2, 0));
        h.Window.MouseMove(start + new Point(30, 0));
        h.Window.MouseUp(start + new Point(30, 0), MouseButton.Left);
        UI.Pump();
        h.Window.MouseMove(start + new Point(60, 0));
        Control<TextBox>(h.Window, "BibleReferenceBox");

        void Drop(IDataTransfer data, Point at)
        {
            h.Window.DragDrop(at, RawDragEventType.DragEnter, data, DragDropEffects.Copy | DragDropEffects.Move, RawInputModifiers.None);
            h.Window.DragDrop(at, RawDragEventType.DragOver, data, DragDropEffects.Copy | DragDropEffects.Move, RawInputModifiers.None);
            h.Window.DragDrop(at, RawDragEventType.Drop, data, DragDropEffects.Copy | DragDropEffects.Move, RawInputModifiers.None);
            UI.Pump();
        }

        var bottom = list.TranslatePoint(new Point(20, list.Bounds.Height - 5), h.Window)!.Value;
        Drop(InternalDrag(vm.Library.Results[0]), bottom);
        await UI.WaitFor(() => vm.ScheduleItems.Count == 1, what: "the dropped song");
        Drop(InternalDrag(vm.Library.Results[1]), bottom);
        await UI.WaitFor(() => vm.ScheduleItems.Count == 2, what: "the second song");

        Directory.CreateDirectory(vm.MediaDirectory);
        var picture = TestFiles.Png(Path.Combine(vm.MediaDirectory, "dragged.png"));
        await vm.RefreshMediaAsync();
        Drop(InternalDrag(vm.MediaFiles.Single()), bottom);
        Assert.Equal(3, vm.ScheduleItems.Count);
        Assert.IsType<ImageItem>(vm.ScheduleItems[2]);

        // A new item (such as the Bible passage) goes in; an item already in the schedule moves.
        Drop(InternalDrag(new TextItem("Dragged", "Some words")), bottom);
        Assert.Equal(4, vm.ScheduleItems.Count);
        var last = vm.ScheduleItems[3];
        UI.Pump();
        var top = ((Control)list.ContainerFromIndex(0)!).TranslatePoint(new Point(10, 2), h.Window)!.Value;
        Drop(InternalDrag(last), top);
        Assert.Same(last, vm.ScheduleItems[0]);
        Assert.Equal(4, vm.ScheduleItems.Count);
        Assert.True(File.Exists(picture));
    });

    private static bool NdiInstalled()
    {
        foreach (var name in NdiNative.Candidates(NdiNative.InstalledVariable))
        {
            if (System.Runtime.InteropServices.NativeLibrary.TryLoad(name, out var handle))
            {
                System.Runtime.InteropServices.NativeLibrary.Free(handle);
                return true;
            }
        }

        return false;
    }

    private static ProjectorHost GetProjector(MainWindow window) =>
        (ProjectorHost)typeof(MainWindow).GetField("_projector", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(window)!;
}
