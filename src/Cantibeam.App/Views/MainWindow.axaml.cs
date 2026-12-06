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
        Opened += async (_, _) => await StartAsync();
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        ScheduleList.AddHandler(DragDrop.DropEvent, OnScheduleDrop);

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

    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    private async Task StartAsync()
    {
        try
        {
            _services = await Task.Run(() => AppServices.StartAsync());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            LoadingText.Text = "Cantibeam could not start: " + ex.Message;
            return;
        }

        ApplyUiTheme(_services.Settings.UiTheme);
        var vm = new MainWindowViewModel(_services, new DialogService(this, _services));
        _projector = new ProjectorHost(this, vm, _services.Settings, NdiHost);
        vm.AttachProjector(_projector);
        DataContext = vm;
        Loading.IsVisible = false;
        Root.IsVisible = true;
        SearchBox.Focus();
        await vm.InitialiseAsync();
        _projector.ApplyNdiSettings();

        // Opened through a file association: "Cantibeam.exe schedule.cbschedule".
        var file = _args.FirstOrDefault(a => a.EndsWith(ScheduleFile.Extension, StringComparison.OrdinalIgnoreCase) || a.EndsWith(".qsch", StringComparison.OrdinalIgnoreCase));
        if (file is not null && File.Exists(file))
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
            _projector?.CloseAll();
            return;
        }

        e.Cancel = true;
        if (await vm.ConfirmDiscardAsync())
        {
            _closingConfirmed = true;
            await (_services?.SaveSettingsAsync() ?? Task.CompletedTask);
            Close();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        ViewModel?.Dispose();
        _services?.Dispose();
    }

    /// <summary>Presentation clickers send PageUp/PageDown, B and period; handle them outside text boxes.</summary>
    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm || FocusManager?.GetFocusedElement() is TextBox)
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
                SearchBox.Focus();
                SearchBox.SelectAll();
                e.Handled = true;
                break;
        }
    }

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
            SongList.Focus();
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

    private void OnSongDoubleTapped(object? sender, TappedEventArgs e) => ViewModel?.AddSelectedSongCommand.Execute(null);

    private void OnScheduleDoubleTapped(object? sender, TappedEventArgs e) => ViewModel?.GoLiveCommand.Execute(null);

    private void OnPreviewDoubleTapped(object? sender, TappedEventArgs e) => ViewModel?.GoLiveCommand.Execute(null);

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
                e.Handled = true;
                break;
            case Key.Down when e.KeyModifiers == KeyModifiers.Alt:
                vm.MoveDownCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Enter:
                vm.GoLiveCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }

    private async void OnScheduleDrop(object? sender, DragEventArgs e)
    {
        if (ViewModel is not { } vm || e.DataTransfer.TryGetFiles() is not { } files)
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
            if (ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp")
            {
                vm.ScheduleItems.Add(new ImageItem(path));
            }
            else if (ext is ".mp4" or ".mkv" or ".mov" or ".avi" or ".webm" or ".wmv" or ".m4v" or ".mpg" or ".mpeg")
            {
                vm.ScheduleItems.Add(new VideoItem(path));
            }
            else if (PresentationRenderer.IsPresentation(path))
            {
                vm.ScheduleItems.Add(new PresentationItem(path));
            }
            else if (ext is ".mp3" or ".wav" or ".ogg" or ".flac" or ".m4a" or ".aac" or ".wma" or ".opus")
            {
                vm.ScheduleItems.Add(new AudioItem(path));
            }
            else if (ext is ScheduleFile.Extension or ".qsch" && await vm.ConfirmDiscardAsync())
            {
                await vm.OpenScheduleFileAsync(path);
                return;
            }
        }
    }

    private void OnExit(object? sender, RoutedEventArgs e) => Close();

    private async void OnAbout(object? sender, RoutedEventArgs e) =>
        await MessageWindow.ShowAsync(this, Loc.T("About Cantibeam"),
            $"Cantibeam {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}\n\n" +
            Loc.T("Free church projection software for lyrics, Bible passages and media.") + "\n\n" +
            Loc.T("Cantibeam is a .NET port of Quelea (https://github.com/quelea-projection/Quelea).") + " " +
            Loc.T("Thank you to Michael Berry and all Quelea contributors for the years of work it builds on.") + "\n\n" +
            Loc.T("Licensed under the GNU General Public License v3."));

    private async void OnShortcuts(object? sender, RoutedEventArgs e) =>
        await MessageWindow.ShowAsync(this, Loc.T("Keyboard shortcuts"), string.Join("\n", Shortcuts.Select(s => s.Keys + "\t" + Loc.T(s.Action))));

    private static readonly (string Keys, string Action)[] Shortcuts =
    [
        ("Ctrl+F", "Search songs"),
        ("Enter", "Add selected song / passage to schedule"),
        ("F5, Ctrl+Enter", "Go live with the previewed item"),
        ("PageDown, Space, Ctrl+Right", "Next slide"),
        ("PageUp, Ctrl+Left", "Previous slide"),
        ("B, ., Ctrl+B", "Black screen"),
        ("Ctrl+T", "Hide text (background only)"),
        ("Ctrl+L", "Show the logo"),
        ("Esc", "Clear live"),
        ("Ctrl+P", "Show/hide projector"),
        ("Alt+Up/Down", "Move schedule item"),
        ("Delete", "Remove schedule item"),
        ("Ctrl+N", "New song"),
        ("Ctrl+O / Ctrl+S", "Open / save schedule"),
    ];
}
