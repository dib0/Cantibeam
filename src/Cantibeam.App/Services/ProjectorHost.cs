using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Cantibeam.App.ViewModels;
using Cantibeam.App.Views;
using Cantibeam.Core.Settings;

namespace Cantibeam.App.Services;

/// <summary>
/// Places the projector, stage and output 2 windows full-screen on their configured screens. With a single
/// screen the projector opens as a normal window, so Cantibeam can be tried on a laptop. Any of them can be an NDI
/// source on the network instead, so a laptop needs no second screen.
/// </summary>
public sealed class ProjectorHost(Window owner, MainWindowViewModel viewModel, AppSettings settings, Panel ndiHost) : IProjectorHost
{
    private ProjectorWindow? _projector;
    private ProjectorWindow? _stage;
    private ProjectorWindow? _output2;
    private readonly Dictionary<NdiSource, IDisposable> _ndi = [];

    // The projector was hidden: the sources that stand in for screens stop too.
    private bool _ndiHidden;

    // The screen choices the windows were last placed for, to tell whether new settings need them moved.
    private (int, string?, int, string?, int, string?)? _placedScreens;
    private bool _watchingScreens;

    private (int, string?, int, string?, int, string?) ScreenChoice =>
        (settings.ProjectorScreen, settings.ProjectorScreenKey, settings.StageScreen, settings.StageScreenKey, settings.Output2Screen, settings.Output2ScreenKey);

    /// <summary>The connected screens, in the order the system lists them.</summary>
    public static IReadOnlyList<ScreenInfo> Describe(IReadOnlyList<Screen> screens) =>
        [.. screens.Select(s => new ScreenInfo(s.DisplayName, s.Bounds.Width, s.Bounds.Height, s.IsPrimary))];

    /// <summary>Starts an NDI source, or says why it cannot; tests put a fake here.</summary>
    internal Func<NdiSource, (IDisposable? Output, string? Problem)>? StartNdi { get; set; }

    public string? NdiProblem { get; private set; }

    /// <summary>Starts and stops NDI sources to match the settings.</summary>
    public void ApplyNdiSettings()
    {
        var wanted = NdiSource.For(settings).Where(s => !(s.ReplacesScreen && _ndiHidden)).ToList();
        foreach (var gone in _ndi.Keys.Except(wanted).ToList())
        {
            _ndi.Remove(gone, out var output);
            output?.Dispose();
        }

        NdiProblem = null;
        foreach (var source in wanted.Where(s => !_ndi.ContainsKey(s)))
        {
            var (output, problem) = StartNdi?.Invoke(source) ?? NdiOutput.Start(ndiHost, viewModel, source);
            if (output is null)
            {
                NdiProblem = viewModel.StatusText = problem ?? string.Empty;
                break;
            }

            _ndi.Add(source, output);
        }

        viewModel.NdiStatus = _ndi.Count == 0 ? string.Empty : Loc.F("NDI: {0}", string.Join(", ", _ndi.Keys.Select(s => s.Name)));
        viewModel.IsProjectorOpen = IsProjectorOpen;
    }

    private void StopNdi()
    {
        foreach (var output in _ndi.Values)
        {
            output.Dispose();
        }

        _ndi.Clear();
    }

    private bool IsOverNdi => settings.ProjectorScreen == ScreenMatcher.Ndi;

    public bool IsProjectorOpen => _projector is { IsVisible: true } || (IsOverNdi && _ndi.Keys.Any(s => s is { Picture: NdiPicture.Projector, ReplacesScreen: true }));

    public IReadOnlyList<ScreenInfo> Screens => Describe(owner.Screens.All);

    public int? MainWindowScreen => owner.Screens.ScreenFromWindow(owner) is { } own ? IndexOf(owner.Screens.All, own) : null;

    public void ShowProjector()
    {
        if (settings.ProjectorScreen == ScreenMatcher.None)
        {
            return;
        }

        _ndiHidden = false;
        ApplyNdiSettings();

        _placedScreens = ScreenChoice;
        if (!_watchingScreens)
        {
            // A projector plugged in (or out) during the service: move the windows to the screens chosen.
            _watchingScreens = true;
            owner.Screens.Changed += (_, _) => OnScreensChanged();
        }

        var screens = owner.Screens.All;
        var infos = Describe(screens);
        var main = owner.Screens.ScreenFromWindow(owner) is { } own ? IndexOf(screens, own) : (int?)null;
        if (!IsOverNdi)
        {
            _projector ??= Create(new ProjectorWindow(stage: false));
            Place(_projector, ScreenMatcher.ForProjector(infos, settings, main) is { } projector ? screens[projector] : null);
        }

        if (ScreenMatcher.ForStage(infos, settings) is { } stage)
        {
            _stage ??= Create(new ProjectorWindow(stage: true));
            Place(_stage, screens[stage]);
        }
        else
        {
            // No stage screen chosen, or it is not connected: no stage window over another screen.
            _stage?.Close();
            _stage = null;
        }

        if (ScreenMatcher.ForOutput2(infos, settings) is { } output2)
        {
            _output2 ??= Create(ProjectorWindow.ForOutput2());
            Place(_output2, screens[output2]);
        }
        else
        {
            _output2?.Close();
            _output2 = null;
        }
    }

    private static int? IndexOf(IReadOnlyList<Screen> screens, Screen screen)
    {
        for (var i = 0; i < screens.Count; i++)
        {
            if (screens[i].Bounds == screen.Bounds)
            {
                return i;
            }
        }

        return null;
    }

    /// <summary>Places the open windows again after a screen was connected or disconnected.</summary>
    public void OnScreensChanged()
    {
        if (IsProjectorOpen)
        {
            ShowProjector();
        }
    }

    public void HideProjector()
    {
        _projector?.Hide();
        _stage?.Hide();
        _output2?.Hide();
        _ndiHidden = true;
        _placedScreens ??= ScreenChoice;
        ApplyNdiSettings();
    }

    public void ApplyScreenSettings()
    {
        var wasOpen = IsProjectorOpen;
        if (_placedScreens is { } placed && placed != ScreenChoice)
        {
            _ndiHidden = false; // Another choice starts afresh.
        }

        ApplyNdiSettings();
        // Reopening the windows makes the projector flash: only do it when the screens changed.
        if (_placedScreens == ScreenChoice)
        {
            return;
        }

        CloseWindows();
        if (wasOpen)
        {
            ShowProjector();
        }
    }

    /// <summary>Closes the projector and stage windows and stops NDI, when Cantibeam closes.</summary>
    public void CloseAll()
    {
        StopNdi();
        CloseWindows();
    }

    private void CloseWindows()
    {
        _projector?.Close();
        _stage?.Close();
        _output2?.Close();
        _projector = null;
        _stage = null;
        _output2 = null;
    }

    private ProjectorWindow Create(ProjectorWindow window)
    {
        window.DataContext = viewModel;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(window, _projector))
            {
                _projector = null;
            }
            else if (ReferenceEquals(window, _stage))
            {
                _stage = null;
            }
            else if (ReferenceEquals(window, _output2))
            {
                _output2 = null;
            }

            viewModel.IsProjectorOpen = IsProjectorOpen;
        };
        return window;
    }

    private static void Place(Window window, Screen? screen)
    {
        if (screen is null)
        {
            // No spare screen: a normal, resizable window for rehearsing on one monitor.
            window.WindowDecorations = WindowDecorations.Full;
            window.WindowState = WindowState.Normal;
            window.Width = 960;
            window.Height = 540;
            window.Topmost = false;
            window.Show();
            return;
        }

        // A full-screen window only moves to another screen after leaving full screen.
        if (window.WindowState == WindowState.FullScreen && window.Position != screen.Bounds.Position)
        {
            window.WindowState = WindowState.Normal;
        }

        window.WindowDecorations = WindowDecorations.None;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Position = screen.Bounds.Position;
        window.Width = screen.Bounds.Width / screen.Scaling;
        window.Height = screen.Bounds.Height / screen.Scaling;
        window.Show();
        window.WindowState = WindowState.FullScreen;

        // Set again even when it was on: that puts the window above another full-screen program on this screen, such as a
        // PowerPoint show, also when Cantibeam is not the active program.
        window.Topmost = false;
        window.Topmost = true;
    }
}
