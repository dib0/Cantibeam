using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Cantibeam.App.Services;
using Cantibeam.App.ViewModels;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Settings;
using Cantibeam.Core.Storage;
using Avalonia.VisualTree;

namespace Cantibeam.App.Views;

public partial class MainWindow : Window
{
    private AppServices? _services;
    private ProjectorHost? _projector;
    private bool _closingConfirmed;
    private readonly string[] _args;

    public MainWindow()
        : this([])
    {
    }

    public MainWindow(string[] args)
    {
        _args = args;
        InitializeComponent();
        FitToScreen();
        PositionChanged += (_, _) => NotePlacement();
        SizeChanged += (_, _) => NotePlacement();
        Opened += async (_, _) => await StartAsync();
        _presenter = KeyDownEvent.AddClassHandler<Window>(OnPresenterKey, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);

        // A ListBox takes Enter and the arrow keys itself, so its own KeyDown handler never saw them:
        // handle the lists' keys on the way down instead. Keys they do not use still reach the list.
        SongList.AddHandler(KeyDownEvent, OnSongListKeyDown, RoutingStrategies.Tunnel);
        MediaList.AddHandler(KeyDownEvent, OnMediaListKeyDown, RoutingStrategies.Tunnel);
        ScheduleList.AddHandler(KeyDownEvent, OnScheduleKeyDown, RoutingStrategies.Tunnel);
        PreviewList.AddHandler(KeyDownEvent, OnPreviewListKeyDown, RoutingStrategies.Tunnel);

        // A right click selects the item under the pointer first, so its menu acts on that item.
        SongList.AddHandler(PointerPressedEvent, SelectOnRightClick, RoutingStrategies.Tunnel);
        ScheduleList.AddHandler(PointerPressedEvent, SelectOnRightClick, RoutingStrategies.Tunnel);
        PreviewList.AddHandler(PointerPressedEvent, SelectOnRightClick, RoutingStrategies.Tunnel);
        ScheduleList.AddHandler(DragDrop.DropEvent, OnScheduleDrop);
        ScheduleList.AddHandler(DragDrop.DragOverEvent, OnScheduleDragOver);
        ScheduleList.AddHandler(DragDrop.DragLeaveEvent, (_, _) => DropLine.IsVisible = false);
        DataContextChanged += (_, _) => WatchTranslationChoice();

        // Songs, the Bible passage, media files and schedule items can be dragged onto the schedule.
        KeepButtonsBesideTitle(PreviewHeader, PreviewTitle, PreviewButtons);
        _arrangeLiveButtons = KeepButtonsBesideTitle(LiveHeader, LiveTitle, LiveButtons);
        EnableDrag(SongList, e => ItemUnder(e) as SongSummary);
        EnableDrag(MediaList, e => ItemUnder(e) as MediaFile);
        EnableDrag(ScheduleList, e => ItemUnder(e) as ScheduleItem);
        EnableDrag(BiblePreview, _ => ViewModel?.PassageItem());

        // One slide of a presentation, dragged from the preview to a place in the schedule, becomes an item of its own.
        EnableDrag(PreviewList, e => ViewModel is { IsPresentationPreviewed: true } && ItemUnder(e) is Slide { Number: > 0 } slide ? slide : null);
        LibraryTabs.SelectionChanged += async (_, e) =>
        {
            // SelectionChanged bubbles up from the lists inside the tabs: only a tab change reads the folder again.
            if (ReferenceEquals(e.Source, LibraryTabs) && LibraryTabs.SelectedIndex == 2 && ViewModel is { } vm)
            {
                await vm.RefreshMediaAsync();
            }
        };

        // Keep the selected entry visible when it changes from code: the live slide moving on during a
        // song, or the song list following a search (Quelea #487).
        foreach (var list in new[] { LiveList, PreviewList, SongList, ScheduleList })
        {
            list.SelectionChanged += (_, _) =>
            {
                if (list.SelectedIndex >= 0)
                {
                    list.ScrollIntoView(list.SelectedIndex);
                }
            };
        }
    }

    /// <summary>
    /// The size to open at on a screen whose usable area is <paramref name="available"/> (in layout units):
    /// the designed 1500x900 when it fits with a margin, otherwise maximised, as on a 1366x768 laptop.
    /// The minimum size never exceeds the screen.
    /// </summary>
    public static (Size Size, Size Minimum, bool Maximise) InitialSize(Size available, Size designed, Size minimum)
    {
        var fits = designed.Width + 40 <= available.Width && designed.Height + 40 <= available.Height;
        var size = new Size(Math.Min(designed.Width, available.Width), Math.Min(designed.Height, available.Height));
        var min = new Size(Math.Min(minimum.Width, available.Width), Math.Min(minimum.Height, available.Height));
        return (size, min, !fits);
    }

    private void FitToScreen()
    {
        if (Screens.Primary is not { } screen)
        {
            return;
        }

        var area = screen.WorkingArea;
        var (size, min, maximise) = InitialSize(new Size(area.Width / screen.Scaling, area.Height / screen.Scaling), new Size(Width, Height), new Size(MinWidth, MinHeight));
        MinWidth = min.Width;
        MinHeight = min.Height;
        Width = size.Width;
        Height = size.Height;
        if (maximise)
        {
            WindowState = WindowState.Maximized;
        }
    }

    // The last place and size while not maximised or minimised, and whether it was maximised before it was minimised.
    private (PixelPoint Position, Size Size)? _normal;
    private bool _maximised;

    /// <summary>Opens the window where and how it was when Cantibeam closed; called before it is shown.</summary>
    public void RestorePlacement()
    {
        if (WindowPlacement.Load((DataPaths ?? AppPaths.Resolve()).WindowFile) is not { } last)
        {
            return;
        }

        var screens = Screens.All.Select(s => (s.WorkingArea, s.Scaling)).ToList();
        if (last.ScreenAmong(screens) is { } index && (last.Screen is null || last.Screen == ProjectorHost.Describe(Screens.All)[index].Key))
        {
            var (area, scaling) = screens[index];
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = new PixelPoint(last.X, last.Y);
            Width = Math.Max(MinWidth, Math.Min(last.Width, area.Width / scaling));
            Height = Math.Max(MinHeight, Math.Min(last.Height, area.Height / scaling));
            _normal = (Position, new Size(Width, Height));
        }

        WindowState = last.Maximised ? WindowState.Maximized : WindowState.Normal;
    }

    // The size and place change a moment before the window says it is maximised: look when that has settled.
    private void NotePlacement() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if (IsVisible && WindowState == WindowState.Normal)
        {
            _normal = (Position, ClientSize);
        }
    }, Avalonia.Threading.DispatcherPriority.Background);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty && WindowState != WindowState.Minimized)
        {
            _maximised = WindowState != WindowState.Normal;
        }
    }

    // Not on a screen that is chosen for the projector, the stage or output 2: the congregation would see this window, or
    // the projector would cover it.
    private void LeaveOutputScreens(Core.Settings.AppSettings settings)
    {
        if (Screens.Primary is not { } primary || Screens.ScreenFromWindow(this) is not { IsPrimary: false } own)
        {
            return;
        }

        var infos = ProjectorHost.Describe(Screens.All);
        var here = Screens.All.ToList().FindIndex(s => s.Bounds == own.Bounds);
        if (here >= 0 && Core.Settings.ScreenMatcher.IsOutput(infos, settings, here))
        {
            var state = WindowState;
            WindowState = WindowState.Normal;
            Position = new PixelPoint(primary.WorkingArea.X + 40, primary.WorkingArea.Y + 40);
            WindowState = state;
        }
    }

    private void SavePlacement()
    {
        var (position, size) = WindowState == WindowState.Normal ? (Position, ClientSize) : _normal ?? (Position, new Size(1500, 900));
        var placement = new WindowPlacement(position.X, position.Y, size.Width, size.Height, _maximised);

        // Maximised on another screen than it was on before: open on that screen again.
        if (WindowState == WindowState.Maximized && Screens.ScreenFromWindow(this) is { } screen && placement.ScreenAmong([(screen.WorkingArea, screen.Scaling)]) is null)
        {
            placement = placement with { X = screen.WorkingArea.X + 40, Y = screen.WorkingArea.Y + 40 };
        }

        if (placement.ScreenAmong([.. Screens.All.Select(s => (s.WorkingArea, s.Scaling))]) is { } on)
        {
            placement = placement with { Screen = ProjectorHost.Describe(Screens.All)[on].Key };
        }

        placement.Save((DataPaths ?? AppPaths.Resolve()).WindowFile);
    }

    /// <summary>Where the data is kept; null finds it as usual (tests use a temporary folder).</summary>
    public AppPaths? DataPaths { get; init; }

    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    private AppComposition? _composition;

    private async Task StartAsync()
    {
        StartupTrace.Step("Main window open; starting the library");
        try
        {
            _services = await Task.Run(() => DataPaths is { } paths ? AppServices.StartAsync(paths) : AppServices.StartAsync());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            LoadingText.Text = "Cantibeam could not start: " + ex.Message;
            StartupTrace.Done("Could not start: " + ex.Message);
            return;
        }

        StartupTrace.Step("Library started; building the screen");
        ApplyUiTheme(_services.Settings.UiTheme);
        LeaveOutputScreens(_services.Settings);
        _composition = AppComposition.Create(_services, new DialogService(this, _services));
        var vm = _composition.ViewModel;
        _projector = new ProjectorHost(this, vm, _services.Settings, NdiHost);
        vm.AttachProjector(_projector);
        DataContext = vm;
        ApplyShortcuts(vm);
        ShowLiveButtons(vm);
        vm.SettingsApplied += (_, _) =>
        {
            ApplyShortcuts(vm);
            ShowLiveButtons(vm);
        };
        Loading.IsVisible = false;
        Root.IsVisible = true;
        // Once the library has been laid out: a box that is not shown yet cannot take focus.
        Avalonia.Threading.Dispatcher.UIThread.Post(() => SearchBox.Focus(), Avalonia.Threading.DispatcherPriority.Loaded);
        await vm.InitialiseAsync();
        StartupTrace.Done("Started");
        _projector.ApplyNdiSettings();
        _composition.Get<Services.StreamDeck.StreamDeckController>().Apply();
        _composition.Get<Services.Midi.MidiController>().Apply();

        // Opened through a file association: "Cantibeam.exe schedule.cbschedule".
        await OpenFromArgumentsAsync(_args, confirm: false);
        if (SingleInstance.Current is { } instance)
        {
            instance.Activated += args => Avalonia.Threading.Dispatcher.UIThread.Post(async () => await OnStartedAgainAsync(args));
        }

        await vm.OfferUpdateAsync();
    }

    /// <summary>Cantibeam was started again: come to the front, and open the schedule it was given.</summary>
    /// <summary>The keyboard shortcuts of the window, as set in Options.</summary>
    private void ApplyShortcuts(MainWindowViewModel vm)
    {
        KeyBindings.Clear();
        KeyBindings.AddRange(vm.Shortcuts.Bindings(vm.ShortcutCommand));
    }

    public async Task OnStartedAgainAsync(string[] args)
    {
        if (WindowState == WindowState.Minimized)
        {
            WindowState = _maximised ? WindowState.Maximized : WindowState.Normal;
        }

        Activate();
        await OpenFromArgumentsAsync(args, confirm: true);
    }

    private async Task OpenFromArgumentsAsync(string[] args, bool confirm)
    {
        var file = args.FirstOrDefault(a => a.EndsWith(ScheduleFile.Extension, StringComparison.OrdinalIgnoreCase) || a.EndsWith(".qsch", StringComparison.OrdinalIgnoreCase));
        if (file is null || !File.Exists(file) || ViewModel is not { } vm)
        {
            return;
        }

        // During a service the open schedule may have unsaved changes: ask first, as File > Open does.
        if (!confirm || await vm.ConfirmDiscardAsync())
        {
            await vm.OpenScheduleFileAsync(Path.GetFullPath(file));
        }
    }

    public static void ApplyUiTheme(UiTheme theme)
    {
        if (Application.Current is { } app)
        {
            app.RequestedThemeVariant = theme switch
            {
                UiTheme.Light => ThemeVariant.Light,
                UiTheme.Dark => ThemeVariant.Dark,
                _ => ThemeVariant.Default,
            };
        }
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_closingConfirmed || ViewModel is not { } vm)
        {
            SavePlacement();
            _projector?.CloseAll();
            return;
        }

        // Closing again while the question is open or the schedule is being saved starts nothing new.
        e.Cancel = true;
        if (_closing)
        {
            return;
        }

        _closing = true;
        try
        {
            if (!await vm.ConfirmDiscardAsync())
            {
                return;
            }

            await SaveSettingsAsync();
            _closingConfirmed = true;
        }
        finally
        {
            _closing = false;
        }

        Close();
    }

    private bool _closing;

    // Settings that cannot be written, as on a full disk, do not keep the program from closing.
    private async Task SaveSettingsAsync()
    {
        try
        {
            await (_services?.SaveSettingsAsync() ?? Task.CompletedTask);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StartupTrace.Step("The settings could not be saved: " + ex.Message);
        }
    }

    /// <summary>Closes like File > Exit and has the program start again (after a restore).</summary>
    public async Task<bool> RestartAsync()
    {
        if (ViewModel is { } vm && !await vm.ConfirmDiscardAsync())
        {
            return false;
        }

        await SaveSettingsAsync();
        _closingConfirmed = true;
        AppRestart.Requested = true;
        Close();
        return true;
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _presenter.Dispose();

        // Closed normally: the copies kept for crash recovery are no longer needed.
        _services?.Recovery.Close();
        _composition?.Dispose();
        _services?.Dispose();
    }

    private readonly IDisposable _presenter;

    /// <summary>
    /// The keys of a presenter (clicker) in every window of Cantibeam. Most send Page Down and Page Up, some the arrow
    /// keys. While a presentation is live they step through it wherever the keyboard focus is: the speaker cannot
    /// know that the operator is looking something up. In the projector windows they always work.
    /// </summary>
    private void OnPresenterKey(Window window, KeyEventArgs e)
    {
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || ViewModel is not { } vm || window is RehearsalWindow || !BelongsHere(window, vm))
        {
            return;
        }

        var isOutput = window is ProjectorWindow;
        if (!isOutput && vm.Live.Item is not PresentationItem)
        {
            return;
        }

        // The arrows also move the cursor in a text box and change a slider, and dialogs use them in their lists.
        var arrows = isOutput || (ReferenceEquals(window, this) && window.FocusManager?.GetFocusedElement() is not (TextBox or Slider or ComboBox or ComboBoxItem or NumericUpDown or MenuItem));
        var command = e.Key switch
        {
            Key.PageDown => vm.NextSlideCommand,
            Key.PageUp => vm.PreviousSlideCommand,
            Key.Right when arrows => vm.NextSlideCommand,
            Key.Left when arrows => vm.PreviousSlideCommand,
            Key.Down or Key.Space when isOutput => vm.NextSlideCommand,
            Key.Up when isOutput => vm.PreviousSlideCommand,
            Key.B or Key.OemPeriod when isOutput => vm.ToggleBlackCommand,
            _ => (System.Windows.Input.ICommand?)null,
        };

        // A key that Options > Shortcuts gives to something else keeps that meaning.
        if (command is null || ShortcutMap.Actions.Any(a => a.Id is not ("next" or "previous" or "black") && vm.Shortcuts.Gestures(a.Id).Any(g => g.Key == e.Key && g.KeyModifiers == KeyModifiers.None)))
        {
            return;
        }

        if (command.CanExecute(null))
        {
            command.Execute(null);
        }

        e.Handled = true;
    }

    // This window, the projector windows and the dialogs opened from here.
    private bool BelongsHere(Window window, MainWindowViewModel vm)
    {
        for (var w = window; w is not null; w = w.Owner as Window)
        {
            if (ReferenceEquals(w, this) || ReferenceEquals(w.DataContext, vm))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Presentation clickers send PageUp/PageDown, B and period; handle them outside text boxes.</summary>
    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm || FocusManager?.GetFocusedElement() is TextBox)
        {
            return;
        }

        // Escape (also pressed to dismiss things) and Space (also presses the focused control) change the
        // live screen only in the Live panel, or with nothing focused. B and period stay everywhere outside text
        // boxes: presentation clickers send them for black, and pressing again undoes it.
        if (e.Key is Key.Escape or Key.Space && !IsLiveFocus())
        {
            return;
        }

        switch (e.Key)
        {
            case Key.B or Key.OemPeriod when e.KeyModifiers == KeyModifiers.None:
                vm.ToggleBlackCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Escape:
                vm.ClearLiveCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Space when FocusManager?.GetFocusedElement() is not Button:
                vm.NextSlideCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.F when e.KeyModifiers == KeyModifiers.Control:
                FocusSearch();
                e.Handled = true;
                break;
            case >= Key.A and <= Key.Z when e.KeyModifiers == KeyModifiers.Shift:
                // Shift+letter jumps to a section of the live song (plain B stays black for clickers).
                e.Handled = vm.TypeSectionKey((char)('A' + (e.Key - Key.A)), DateTimeOffset.Now);
                break;
            case >= Key.D0 and <= Key.D9 when e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift:
                e.Handled = vm.TypeSectionKey((char)('0' + (e.Key - Key.D0)), DateTimeOffset.Now);
                break;
            case >= Key.NumPad0 and <= Key.NumPad9 when e.KeyModifiers == KeyModifiers.None:
                e.Handled = vm.TypeSectionKey((char)('0' + (e.Key - Key.NumPad0)), DateTimeOffset.Now);
                break;
        }
    }

    private bool IsLiveFocus() =>
        FocusManager?.GetFocusedElement() is not Visual focused || ReferenceEquals(focused, this) || LivePanel.IsVisualAncestorOf(focused);

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            vm.AddSelectedSongCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Down)
        {
            // A ListBox cannot take focus itself; its selected (or first) song can.
            (SongList.ContainerFromIndex(Math.Max(0, SongList.SelectedIndex)) as Control)?.Focus();
            e.Handled = true;
        }
    }

    private void OnSongListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ViewModel?.AddSelectedSongCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnReferenceKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ViewModel?.AddPassageCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnStageMessageMenu(object? sender, RoutedEventArgs e) => StageButton.Flyout?.ShowAt(StageButton);

    private void OnRecordingOpened(object? sender, EventArgs e) => _ = (DataContext as MainWindowViewModel)?.Recording.LoadDevicesAsync(CaptureDevices.Sound);

    private void OnMusicTrackDoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Control)?.DataContext is MusicTrack track)
        {
            ViewModel?.Music.PlayTrack(track);
        }
    }

    private void OnStageFlyoutOpened(object? sender, EventArgs e) => Avalonia.Threading.Dispatcher.UIThread.Post(() => StageMessageBox.Focus());

    // Enter shows the message; Escape closes the flyout as usual.
    private void OnStageMessageKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel is { } vm)
        {
            vm.Stage.SendMessageCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnSongDoubleTapped(object? sender, TappedEventArgs e) => ViewModel?.AddSelectedSongCommand.Execute(null);

    private void OnScheduleDoubleTapped(object? sender, TappedEventArgs e) => ViewModel?.GoLiveCommand.Execute(null);

    /// <summary>The menu of the preview's slides is for presentations, whose slides can be used apart.</summary>
    private void OnPreviewMenuOpening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (ViewModel is not { IsPresentationPreviewed: true } vm)
        {
            e.Cancel = true;
            return;
        }

        vm.RenameSlideCommand.NotifyCanExecuteChanged();
        vm.CopySlideCommand.NotifyCanExecuteChanged();
        vm.SplitPresentationCommand.NotifyCanExecuteChanged();
    }

    // F2 in the preview's list names the chosen slide of a presentation.
    private void OnPreviewListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F2 && ViewModel is { } vm && vm.RenameSlideCommand.CanExecute(null))
        {
            vm.RenameSlideCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnPreviewDoubleTapped(object? sender, TappedEventArgs e) => ViewModel?.GoLiveCommand.Execute(null);

    // The verses are taken when the box is left, as well as with Enter.
    private void OnVersesLostFocus(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        ViewModel?.ChooseVersesCommand.Execute((sender as TextBox)?.Text);

    private MainWindowViewModel? _translationSource;

    /// <summary>Keeps the schedule menu's Translation entries in step with the selected song.</summary>
    private void WatchTranslationChoice()
    {
        if (_translationSource is not null)
        {
            _translationSource.PropertyChanged -= OnTranslationChoiceChanged;
        }

        _translationSource = ViewModel;
        if (_translationSource is not null)
        {
            _translationSource.PropertyChanged += OnTranslationChoiceChanged;
        }

        FillTranslationMenu();
    }

    private void OnTranslationChoiceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindowViewModel.TranslationOptions) or nameof(MainWindowViewModel.SelectedTranslationOption))
        {
            FillTranslationMenu();
        }
    }

    /// <summary>Lists the selected song's translations in the schedule menu, the one shown ticked.</summary>
    private void FillTranslationMenu()
    {
        TranslationMenu.Items.Clear();
        if (ViewModel is not { } vm)
        {
            return;
        }

        foreach (var option in vm.TranslationOptions)
        {
            TranslationMenu.Items.Add(new MenuItem
            {
                Header = option.Label,
                ToggleType = MenuItemToggleType.Radio,
                GroupName = "Translation",
                IsChecked = Equals(option, vm.SelectedTranslationOption),
                Command = vm.ChooseTranslationCommand,
                CommandParameter = option.Name,
            });
        }
    }

    private void OnScheduleKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Delete:
                vm.RemoveFromScheduleCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Up when e.KeyModifiers == KeyModifiers.Alt:
                vm.MoveUpCommand.Execute(null);
                FocusSelectedScheduleItem();
                e.Handled = true;
                break;
            case Key.Down when e.KeyModifiers == KeyModifiers.Alt:
                vm.MoveDownCommand.Execute(null);
                FocusSelectedScheduleItem();
                e.Handled = true;
                break;
            case Key.Enter:
                vm.GoLiveCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.F2 when vm.RenameItemCommand.CanExecute(null):
                vm.RenameItemCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }

    // Moving an item replaces its row, which takes the keyboard focus with it: give it back, so the item can be moved again.
    private void FocusSelectedScheduleItem() =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() => (ScheduleList.ContainerFromIndex(ScheduleList.SelectedIndex) as Control)?.Focus(), Avalonia.Threading.DispatcherPriority.Loaded);

    private static readonly DataFormat<LibraryDrag> DragFormat = DataFormat.CreateInProcessFormat<LibraryDrag>("cantibeam-schedule-item");

    /// <summary>
    /// Says that a drag is one of Cantibeam's own. macOS ends the app when a dragged item has nothing to put on
    /// its pasteboard, and <see cref="DragFormat"/> never leaves the process, so this goes along with it.
    /// </summary>
    private static readonly DataFormat<string> DragMarkerFormat = DataFormat.CreateStringApplicationFormat("cantibeam-schedule-item");

    /// <summary>What is being dragged: a song summary, a media file, a new or an existing schedule item.</summary>
    private sealed record LibraryDrag(object Payload);

    /// <summary>What a drag of <paramref name="drag"/> carries.</summary>
    private static DataTransfer DragData(LibraryDrag drag)
    {
        var item = new DataTransferItem();
        item.Set(DragFormat, drag);
        item.Set(DragMarkerFormat, "1");
        var data = new DataTransfer();
        data.Add(item);
        return data;
    }

    /// <summary>The drag that started in this window and is still going on.</summary>
    private LibraryDrag? _activeDrag;

    /// <summary>What is dragged over or dropped on the schedule, when it is one of Cantibeam's own drags.</summary>
    private LibraryDrag? DragOf(DragEventArgs e) =>
        e.DataTransfer.TryGetValue(DragFormat)
        // Where the system hands the drop back without what stayed in the process, the marker still comes along.
        ?? (e.DataTransfer.Contains(DragMarkerFormat) ? _activeDrag : null);

    private PointerPressedEventArgs? _dragPress;
    private Control? _dragSource;
    private object? _dragPayload;
    private Point _dragOrigin;

    private static object? ItemUnder(PointerEventArgs e) =>
        (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext;

    /// <summary>Starts a drag once the pointer moves a few pixels with the left button held on <paramref name="source"/>.</summary>
    private void EnableDrag(Control source, Func<PointerEventArgs, object?> payloadAt)
    {
        source.AddHandler(PointerPressedEvent, (_, e) =>
        {
            _dragPress = null;
            if (e.GetCurrentPoint(source).Properties.IsLeftButtonPressed && payloadAt(e) is { } payload)
            {
                _dragPress = e;
                _dragSource = source;
                _dragPayload = payload;
                _dragOrigin = e.GetPosition(this);
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);

        source.AddHandler(PointerMovedEvent, async (_, e) =>
        {
            if (_dragPress is not { } press || !ReferenceEquals(_dragSource, source) || _dragPayload is not { } payload)
            {
                return;
            }

            var moved = e.GetPosition(this) - _dragOrigin;
            if (Math.Abs(moved.X) + Math.Abs(moved.Y) < 8)
            {
                return;
            }

            _dragPress = null;
            var drag = new LibraryDrag(payload);
            _activeDrag = drag;
            try
            {
                await DragDrop.DoDragDropAsync(press, DragData(drag), payload is ScheduleItem item && ViewModel?.ScheduleItems.Contains(item) == true ? DragDropEffects.Move : DragDropEffects.Copy);
            }
            finally
            {
                if (ReferenceEquals(_activeDrag, drag))
                {
                    _activeDrag = null;
                }

                DropLine.IsVisible = false;
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);

        source.AddHandler(PointerReleasedEvent, (_, _) => _dragPress = null, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    /// <summary>
    /// Keeps a panel's buttons on the title's row while they fit there in one row; in a narrower column they go
    /// below the title, where they have the whole width and wrap from the right.
    /// </summary>
    private static Action KeepButtonsBesideTitle(Grid header, Control title, WrapPanel buttons)
    {
        header.SizeChanged += (_, _) => Arrange();
        return Arrange;

        void Arrange()
        {
            var shown = buttons.Children.Where(c => c.IsVisible).ToList();
            var row = shown.Sum(c => c.DesiredSize.Width) + (buttons.ItemSpacing * Math.Max(0, shown.Count - 1));
            var beside = title.DesiredSize.Width + header.ColumnSpacing + row <= header.Bounds.Width;
            Grid.SetRow(buttons, beside ? 0 : 1);
            Grid.SetColumn(buttons, beside ? 1 : 0);
            Grid.SetColumnSpan(buttons, beside ? 1 : 2);
        }
    }

    private readonly Action _arrangeLiveButtons;

    /// <summary>Leaves out the buttons above the live picture that the options turned off.</summary>
    private void ShowLiveButtons(MainWindowViewModel vm)
    {
        foreach (var button in LiveButtons.Children)
        {
            button.IsVisible = button.Tag is not string id || vm.ShowsLiveButton(id);
        }

        // After the buttons shown again have been measured.
        Avalonia.Threading.Dispatcher.UIThread.Post(_arrangeLiveButtons, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>Where a drop would land: the index of the item the pointer is above the middle of.</summary>
    private int DropIndex(DragEventArgs e, out double lineY)
    {
        var count = ScheduleList.ItemCount;
        lineY = 0;
        for (var i = 0; i < count; i++)
        {
            if (ScheduleList.ContainerFromIndex(i) is not Control container)
            {
                continue;
            }

            var top = container.TranslatePoint(default, DropLayer) ?? default;
            lineY = top.Y + container.Bounds.Height;
            if (e.GetPosition(container).Y < container.Bounds.Height / 2)
            {
                lineY = top.Y;
                return i;
            }
        }

        return count;
    }

    private void OnScheduleDragOver(object? sender, DragEventArgs e)
    {
        var drag = DragOf(e);
        if (drag is null && !e.DataTransfer.Contains(DataFormat.File))
        {
            e.DragEffects = DragDropEffects.None;
            DropLine.IsVisible = false;
            return;
        }

        e.DragEffects = drag?.Payload is ScheduleItem item && ViewModel?.ScheduleItems.Contains(item) == true
            ? DragDropEffects.Move
            : DragDropEffects.Copy;
        DropIndex(e, out var y);
        DropLine.Width = Math.Max(0, ScheduleList.Bounds.Width - 8);
        Canvas.SetLeft(DropLine, 4);
        Canvas.SetTop(DropLine, Math.Max(0, y - 1.5));
        DropLine.IsVisible = true;
    }

    private async void OnScheduleDrop(object? sender, DragEventArgs e)
    {
        DropLine.IsVisible = false;
        if (ViewModel is not { } vm)
        {
            return;
        }

        var index = DropIndex(e, out _);
        if (DragOf(e) is { } drag)
        {
            switch (drag.Payload)
            {
                case ScheduleItem item when vm.ScheduleItems.Contains(item):
                    vm.MoveItemBefore(item, index);
                    break;
                case ScheduleItem item:
                    vm.InsertItem(item, index);
                    break;
                case SongSummary song when await vm.SongItemAsync(song) is { } songItem:
                    vm.InsertItem(songItem, index);
                    break;
                case MediaFile file when MainWindowViewModel.ItemForFile(file.Path) is { } media:
                    vm.InsertItem(media, index);
                    break;
                case Slide slide when vm.SlideItem(slide) is { } part:
                    vm.InsertItem(part, index);
                    break;
            }

            return;
        }

        if (e.DataTransfer.TryGetFiles() is not { } files)
        {
            return;
        }

        foreach (var file in files)
        {
            if (file.TryGetLocalPath() is not { } path)
            {
                continue;
            }

            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext is ScheduleFile.Extension or ".qsch")
            {
                if (await vm.ConfirmDiscardAsync())
                {
                    await vm.OpenScheduleFileAsync(path);
                }

                return;
            }

            if (MainWindowViewModel.ItemForFile(path) is { } item)
            {
                vm.InsertItem(item, index++);
            }
        }
    }

    private void OnMediaDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (MediaList.SelectedItem is MediaFile file)
        {
            ViewModel?.AddMediaFile(file);
        }
    }

    private void OnMediaListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Shift) && MediaList.SelectedItem is MediaFile live)
        {
            ViewModel?.ShowMediaLive(live);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter && MediaList.SelectedItem is MediaFile file)
        {
            ViewModel?.AddMediaFile(file);
            e.Handled = true;
        }
    }

    private async void OnOpenMediaFolder(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        Directory.CreateDirectory(vm.MediaDirectory);
        await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(vm.MediaDirectory));
    }

    private void OnExit(object? sender, RoutedEventArgs e) => Close();

    // Songs and passages are chosen in the library: show the tab and put the cursor where to type.
    private void OnAddSong(object? sender, RoutedEventArgs e)
    {
        LibraryTabs.SelectedIndex = 0;
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void OnAddPassage(object? sender, RoutedEventArgs e)
    {
        LibraryTabs.SelectedIndex = 1;
        BibleReferenceBox.Focus();
        BibleReferenceBox.SelectAll();
    }

    private static void SelectOnRightClick(object? sender, PointerPressedEventArgs e)
    {
        if (sender is ListBox list && e.GetCurrentPoint(list).Properties.IsRightButtonPressed
            && (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { } container)
        {
            list.SelectedItem = list.ItemFromContainer(container);
        }
    }

    /// <summary>Cantibeam's own repository, from Directory.Build.props.</summary>
    public static string RepositoryUrl => UpdateChecker.RepositoryUrl;

    private async void OnAbout(object? sender, RoutedEventArgs e) =>
        await MessageWindow.ShowAsync(this, Loc.T("About Cantibeam"),
            $"Cantibeam {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}\n\n" +
            Loc.T("Free church projection software for lyrics, Bible passages and media.") + "\n\n" +
            Loc.F("Source code, updates and bug reports: {0}", RepositoryUrl) + "\n\n" +
            Loc.T("Cantibeam is a .NET port of Quelea (https://github.com/quelea-projection/Quelea).") + " " +
            Loc.T("Thank you to Michael Berry and all Quelea contributors for the years of work it builds on.") + "\n\n" +
            Loc.T("Licensed under the GNU General Public License v3."));

    private async void OnOpenLogFolder(object? sender, RoutedEventArgs e)
    {
        var folder = (_services?.Paths ?? DataPaths ?? AppPaths.Resolve()).LogsDirectory;
        Directory.CreateDirectory(folder);
        await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(folder));
    }

    private async void OnShortcuts(object? sender, RoutedEventArgs e) => await new ShortcutsWindow((DataContext as MainWindowViewModel)?.Shortcuts).ShowDialog(this);

    // Ctrl+F searches where the user is: the Bible reference on the Bible tab, the songs anywhere else.
    // A box on a hidden tab cannot take focus, so switch to the Songs tab first and focus once it shows.
    private void FocusSearch()
    {
        var box = LibraryTabs.SelectedIndex == 1 ? BibleReferenceBox : SearchBox;
        if (box == SearchBox && LibraryTabs.SelectedIndex != 0)
        {
            LibraryTabs.SelectedIndex = 0;
        }

        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            box.Focus();
            box.SelectAll();
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }
}
