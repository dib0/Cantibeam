using System.Collections.ObjectModel;
using Avalonia.Threading;
using Cantibeam.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using FollowStatus = Cantibeam.App.Services.StandbyStatus;

namespace Cantibeam.App.ViewModels;

// The health light in the status bar: projector, video player, servers, disk space, memory, portal and standby.
public sealed partial class MainWindowViewModel
{
    /// <summary>How often the health light looks again.</summary>
    public static readonly TimeSpan HealthInterval = TimeSpan.FromSeconds(5);

    private DispatcherTimer? _healthTimer;

    /// <summary>Every part the health light looks at, for its details.</summary>
    public ObservableCollection<HealthCheck> HealthChecks { get; } = [];

    /// <summary>The worst of <see cref="HealthChecks"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHealthWarning), nameof(IsHealthProblem))]
    public partial HealthLevel Health { get; private set; }

    public bool IsHealthWarning => Health == HealthLevel.Warning;

    public bool IsHealthProblem => Health == HealthLevel.Problem;

    /// <summary>The short description shown when the mouse is over the light.</summary>
    [ObservableProperty]
    public partial string HealthSummary { get; private set; } = string.Empty;

    private void StartHealthLight()
    {
        _healthTimer = new DispatcherTimer { Interval = HealthInterval };
        _healthTimer.Tick += (_, _) => RefreshHealth();
        _healthTimer.Start();
        RefreshHealth();
    }

    /// <summary>Looks at every part again and updates the light.</summary>
    public void RefreshHealth()
    {
        var checks = ServiceHealth.Evaluate(HealthInputsNow());
        for (var i = 0; i < checks.Count; i++)
        {
            if (i < HealthChecks.Count)
            {
                if (HealthChecks[i] != checks[i])
                {
                    HealthChecks[i] = checks[i];
                }
            }
            else
            {
                HealthChecks.Add(checks[i]);
            }
        }

        while (HealthChecks.Count > checks.Count)
        {
            HealthChecks.RemoveAt(HealthChecks.Count - 1);
        }

        Health = ServiceHealth.Worst(checks);
        HealthSummary = ServiceHealth.Summary(checks);
    }

    /// <summary>For tests: replaces what the computer itself says (disk space and memory).</summary>
    internal Func<HealthInputs, HealthInputs>? AdjustHealthInputs { get; set; }

    private HealthInputs HealthInputsNow()
    {
        var settings = _services.Settings;
        var playback = LiveControl.Playback;
        var background = LiveControl.BackgroundPlayback;
        var memory = GC.GetGCMemoryInfo();
        var inputs = new HealthInputs
        {
            ScreenCount = _projector?.Screens.Count ?? 1,
            IsProjectorOpen = _projector?.IsProjectorOpen ?? false,
            IsProjectorOff = IsProjectorOff,
            IsProjectorOverNdi = settings.ProjectorScreen == Core.Settings.ScreenMatcher.Ndi,
            IsLive = Live.Item is not null || LiveControl.IsBlack || LiveControl.IsLogoShown,
            MediaBusyFor = playback.BusyFor > background.BusyFor ? playback.BusyFor : background.BusyFor,
            MediaRestartedAt = Latest(playback.LastRestart, background.LastRestart),
            RemoteWanted = settings.RemoteEnabled,
            RemoteRunning = _network.IsRemoteRunning,
            McpWanted = settings.McpEnabled && !string.IsNullOrWhiteSpace(settings.McpTokenValue),
            McpRunning = _network.IsMcpRunning,
            FreeDiskBytes = FreeSpace(_services.Paths.Root),
            MemoryLoad = memory.TotalAvailableMemoryBytes > 0 && memory.MemoryLoadBytes > 0
                ? (double)memory.MemoryLoadBytes / memory.TotalAvailableMemoryBytes
                : null,
            ProcessMemoryBytes = Environment.WorkingSet,
            PortalStatus = _portal.Sync.Status,
            PortalLastSynced = _portal.Sync.LastSynced,
            PortalError = _portal.Sync.LastError,
            StandbyStatus = IsStandby ? StandbyStatus : null,
            StandbyLevel = IsStandbyTakenOver
                ? HealthLevel.Problem
                : _standby?.Status is FollowStatus.Following or FollowStatus.MainClosed or null
                    ? HealthLevel.Good
                    : HealthLevel.Warning,
            Now = DateTime.UtcNow,
        };
        return AdjustHealthInputs?.Invoke(inputs) ?? inputs;
    }

    private static DateTime? Latest(DateTime? a, DateTime? b) => a is null ? b : b is null ? a : a > b ? a : b;

    private static long? FreeSpace(string folder)
    {
        try
        {
            return Path.GetPathRoot(folder) is { Length: > 0 } root ? new DriveInfo(root).AvailableFreeSpace : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
