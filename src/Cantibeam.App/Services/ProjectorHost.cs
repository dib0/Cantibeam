using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Cantibeam.App.ViewModels;
using Cantibeam.App.Views;
using Cantibeam.Core.Settings;

namespace Cantibeam.App.Services;

/// <summary>
/// Places the projector and stage windows full-screen on their configured screens. With a single
/// screen the projector opens as a normal window, so Cantibeam can be tried on a laptop.
/// </summary>
public sealed class ProjectorHost(Window owner, MainWindowViewModel viewModel, AppSettings settings, Panel ndiHost) : IProjectorHost
{
    private ProjectorWindow? _projector;
    private ProjectorWindow? _stage;
    private NdiOutput? _ndi;
    private string? _ndiName;

    // The screens the windows were last placed on, to tell whether new settings need them moved.
    private (int Projector, int Stage)? _placedScreens;

    /// <summary>Starts, renames or stops the NDI source to match the settings.</summary>
    public void ApplyNdiSettings()
    {
        if (!settings.NdiEnabled)
        {
            StopNdi();
            viewModel.NdiStatus = string.Empty;
            return;
        }

        if (_ndi is not null && _ndiName == settings.NdiName)
        {
            return;
        }

        StopNdi();
        var (output, problem) = NdiOutput.Start(ndiHost, viewModel, settings.NdiName);
        _ndi = output;
        _ndiName = settings.NdiName;
        viewModel.NdiStatus = output is null ? string.Empty : Loc.F("NDI: {0}", settings.NdiName);
        if (problem is not null)
        {
            viewModel.StatusText = problem;
        }
    }

    private void StopNdi()
    {
        _ndi?.Dispose();
        _ndi = null;
    }

    public bool IsProjectorOpen => _projector is { IsVisible: true };

    public void ShowProjector()
    {
        if (settings.ProjectorScreen == -2)
        {
            return;
        }

        _placedScreens = (settings.ProjectorScreen, settings.StageScreen);
        _projector ??= Create(stage: false);
        Place(_projector, PickScreen(settings.ProjectorScreen, avoidPrimary: true));
        if (settings.StageScreen >= 0)
        {
            _stage ??= Create(stage: true);
            Place(_stage, PickScreen(settings.StageScreen, avoidPrimary: false));
        }
    }

    public void HideProjector()
    {
        _projector?.Hide();
        _stage?.Hide();
    }

    public void ApplyScreenSettings()
    {
        ApplyNdiSettings();
        // Reopening the windows makes the projector flash: only do it when the screens changed.
        if (_placedScreens == (settings.ProjectorScreen, settings.StageScreen))
        {
            return;
        }

        var wasOpen = IsProjectorOpen;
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
        _projector = null;
        _stage = null;
    }

    private ProjectorWindow Create(bool stage)
    {
        var window = new ProjectorWindow(stage) { DataContext = viewModel };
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

            viewModel.IsProjectorOpen = IsProjectorOpen;
        };
        return window;
    }

    private Screen? PickScreen(int index, bool avoidPrimary)
    {
        var screens = owner.Screens.All;
        if (index >= 0 && index < screens.Count)
        {
            return screens[index];
        }

        if (avoidPrimary)
        {
            return screens.FirstOrDefault(s => !s.IsPrimary && !ReferenceEquals(s, owner.Screens.ScreenFromWindow(owner)));
        }

        return null;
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

        window.WindowDecorations = WindowDecorations.None;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Position = screen.Bounds.Position;
        window.Width = screen.Bounds.Width / screen.Scaling;
        window.Height = screen.Bounds.Height / screen.Scaling;
        window.Topmost = true;
        window.Show();
        window.WindowState = WindowState.FullScreen;
    }
}
