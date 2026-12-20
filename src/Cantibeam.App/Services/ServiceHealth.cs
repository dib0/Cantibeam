using System.Globalization;
using Cantibeam.Sync.Client;

namespace Cantibeam.App.Services;

/// <summary>How a part of the service is doing, from best to worst.</summary>
public enum HealthLevel
{
    Good,
    Warning,
    Problem,
}

/// <summary>One part of the service and how it is doing, in the user's words.</summary>
public sealed record HealthCheck(string Name, HealthLevel Level, string Message)
{
    public bool IsGood => Level == HealthLevel.Good;

    public bool IsWarning => Level == HealthLevel.Warning;

    public bool IsProblem => Level == HealthLevel.Problem;
}

/// <summary>What the health light looks at, gathered on the UI thread.</summary>
public sealed record HealthInputs
{
    public int ScreenCount { get; init; } = 2;

    public bool IsProjectorOpen { get; init; }

    /// <summary>The projector was turned off with its button, so it is closed on purpose.</summary>
    public bool IsProjectorOff { get; init; }

    /// <summary>The projector picture goes over the network instead of to a screen.</summary>
    public bool IsProjectorOverNdi { get; init; }

    /// <summary>Whether something is live (or the screen is black or shows the logo on purpose).</summary>
    public bool IsLive { get; init; }

    /// <summary>How long the busiest video player has been busy with one call.</summary>
    public TimeSpan MediaBusyFor { get; init; }

    /// <summary>When a hung video player was last replaced (UTC), or null.</summary>
    public DateTime? MediaRestartedAt { get; init; }

    public bool RemoteWanted { get; init; }

    public bool RemoteRunning { get; init; }

    public bool McpWanted { get; init; }

    public bool McpRunning { get; init; }

    /// <summary>Free space on the drive with Cantibeam's data, or null when unknown.</summary>
    public long? FreeDiskBytes { get; init; }

    /// <summary>The share of the computer's memory in use (0 to 1), or null when unknown.</summary>
    public double? MemoryLoad { get; init; }

    /// <summary>The memory Cantibeam itself uses.</summary>
    public long ProcessMemoryBytes { get; init; }

    public SyncStatus PortalStatus { get; init; } = SyncStatus.NotLinked;

    /// <summary>When the portal was last synced (UTC), or null.</summary>
    public DateTimeOffset? PortalLastSynced { get; init; }

    public string? PortalError { get; init; }

    /// <summary>The standby's status line when this computer is a standby, or null.</summary>
    public string? StandbyStatus { get; init; }

    /// <summary>Whether the standby took over the screen, or cannot follow the main computer.</summary>
    public HealthLevel StandbyLevel { get; init; }

    /// <summary>Now, in UTC.</summary>
    public DateTime Now { get; init; } = DateTime.UtcNow;
}

/// <summary>
/// The status-bar health light: projector, video player, network servers, disk space, memory, portal sync and the
/// standby computer, each good, worth a look, or a problem, so trouble is seen before the congregation notices.
/// </summary>
public static class ServiceHealth
{
    /// <summary>A video player busy this long with one call is about to hang (it is replaced after 15 seconds).</summary>
    public static readonly TimeSpan MediaSlow = TimeSpan.FromSeconds(3);

    /// <summary>How long a replaced video player stays worth a look.</summary>
    public static readonly TimeSpan MediaRestartShown = TimeSpan.FromMinutes(10);

    public const long DiskWarningBytes = 2L * 1024 * 1024 * 1024;

    public const long DiskProblemBytes = 500L * 1024 * 1024;

    public const double MemoryWarningLoad = 0.85;

    public const double MemoryProblemLoad = 0.95;

    /// <summary>A portal not synced for this long, though linked, is worth a look.</summary>
    public static readonly TimeSpan PortalStale = TimeSpan.FromHours(1);

    public static IReadOnlyList<HealthCheck> Evaluate(HealthInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        List<HealthCheck> checks =
        [
            Projector(inputs),
            Media(inputs),
            Servers(inputs),
            Disk(inputs),
            Memory(inputs),
            Portal(inputs),
        ];
        if (inputs.StandbyStatus is { } standby)
        {
            checks.Add(new HealthCheck(Loc.T("Standby"), inputs.StandbyLevel, standby));
        }

        return checks;
    }

    public static HealthLevel Worst(IEnumerable<HealthCheck> checks) =>
        checks.Select(c => c.Level).DefaultIfEmpty(HealthLevel.Good).Max();

    /// <summary>The short description for the mouse-over: all is well, or what needs a look first.</summary>
    public static string Summary(IReadOnlyList<HealthCheck> checks)
    {
        ArgumentNullException.ThrowIfNull(checks);
        var worst = Worst(checks);
        if (worst == HealthLevel.Good)
        {
            return Loc.T("All is well: projector, video player, servers, disk space, memory and portal. Click for details.");
        }

        var first = checks.Where(c => c.Level == worst).ToList();
        var head = worst == HealthLevel.Problem ? Loc.T("Needs attention now:") : Loc.T("Worth a look:");
        var more = checks.Count(c => c.Level != HealthLevel.Good) - 1;
        return head + " " + first[0].Message + (more > 0 ? " " + Loc.F("(and {0} more; click for details)", more) : " " + Loc.T("Click for details."));
    }

    private static HealthCheck Projector(HealthInputs i)
    {
        var name = Loc.T("Projector");
        if (!i.IsProjectorOpen)
        {
            return i.IsLive && i.IsProjectorOff
                ? new HealthCheck(name, HealthLevel.Warning, Loc.T("The projector is off. Turn it on with the projector button to show what is live."))
                : i.IsLive
                ? new HealthCheck(name, HealthLevel.Problem, Loc.T("Something is live, but the projector window is closed."))
                : new HealthCheck(name, HealthLevel.Good, Loc.T("Not shown; nothing is live."));
        }

        if (i.IsProjectorOverNdi)
        {
            return new HealthCheck(name, HealthLevel.Good, Loc.T("Sent over NDI."));
        }

        return i.ScreenCount < 2
            ? new HealthCheck(name, HealthLevel.Warning, Loc.T("Only one screen is connected: check the projector's cable and power."))
            : new HealthCheck(name, HealthLevel.Good, Loc.F("Shown; {0} screens connected.", i.ScreenCount));
    }

    private static HealthCheck Media(HealthInputs i)
    {
        var name = Loc.T("Video player");
        if (i.MediaBusyFor >= MediaSlow)
        {
            return new HealthCheck(name, HealthLevel.Warning, Loc.F("Busy with one step for {0} seconds; it is replaced if it does not respond.", (int)i.MediaBusyFor.TotalSeconds));
        }

        if (i.MediaRestartedAt is { } restarted && i.Now - restarted < MediaRestartShown)
        {
            return new HealthCheck(name, HealthLevel.Warning, Loc.F("It stopped responding and was started again at {0}.",
                restarted.ToLocalTime().ToString("t", CultureInfo.CurrentCulture)));
        }

        return new HealthCheck(name, HealthLevel.Good, Loc.T("Responds."));
    }

    private static HealthCheck Servers(HealthInputs i)
    {
        var name = Loc.T("Servers");
        var down = new List<string>();
        if (i.RemoteWanted && !i.RemoteRunning)
        {
            down.Add(Loc.T("The lyrics page and remote are not running."));
        }

        if (i.McpWanted && !i.McpRunning)
        {
            down.Add(Loc.T("The connection for AI assistants is not running."));
        }

        if (down.Count > 0)
        {
            return new HealthCheck(name, HealthLevel.Problem, string.Join(" ", down) + " " + Loc.T("Check the ports in Options > Network."));
        }

        return !i.RemoteWanted && !i.McpWanted
            ? new HealthCheck(name, HealthLevel.Good, Loc.T("None turned on."))
            : new HealthCheck(name, HealthLevel.Good, Loc.T("Running."));
    }

    private static HealthCheck Disk(HealthInputs i)
    {
        var name = Loc.T("Disk space");
        if (i.FreeDiskBytes is not { } free)
        {
            return new HealthCheck(name, HealthLevel.Good, Loc.T("Unknown."));
        }

        var text = Size(free);
        return free < DiskProblemBytes
            ? new HealthCheck(name, HealthLevel.Problem, Loc.F("Only {0} free: recordings, backups and saving may fail. Free up space.", text))
            : free < DiskWarningBytes
                ? new HealthCheck(name, HealthLevel.Warning, Loc.F("Only {0} free.", text))
                : new HealthCheck(name, HealthLevel.Good, Loc.F("{0} free.", text));
    }

    private static HealthCheck Memory(HealthInputs i)
    {
        var name = Loc.T("Memory");
        var own = Size(i.ProcessMemoryBytes);
        if (i.MemoryLoad is not { } load)
        {
            return new HealthCheck(name, HealthLevel.Good, Loc.F("Cantibeam uses {0}.", own));
        }

        var percent = (int)Math.Round(load * 100);
        return load >= MemoryProblemLoad
            ? new HealthCheck(name, HealthLevel.Problem, Loc.F("The computer's memory is {0}% full (Cantibeam uses {1}). Close other programs.", percent, own))
            : load >= MemoryWarningLoad
                ? new HealthCheck(name, HealthLevel.Warning, Loc.F("The computer's memory is {0}% full (Cantibeam uses {1}).", percent, own))
                : new HealthCheck(name, HealthLevel.Good, Loc.F("{0}% in use; Cantibeam uses {1}.", percent, own));
    }

    private static HealthCheck Portal(HealthInputs i)
    {
        var name = Loc.T("Portal sync");
        return i.PortalStatus switch
        {
            SyncStatus.NotLinked => new HealthCheck(name, HealthLevel.Good, Loc.T("Not linked.")),
            SyncStatus.Syncing => new HealthCheck(name, HealthLevel.Good, Loc.T("Syncing...")),
            SyncStatus.Failed => new HealthCheck(name, HealthLevel.Warning, string.IsNullOrWhiteSpace(i.PortalError)
                ? Loc.T("The last sync failed; it is tried again in 10 minutes.")
                : Loc.F("The last sync failed ({0}); it is tried again in 10 minutes.", i.PortalError)),
            _ when i.PortalLastSynced is { } last && i.Now - last.UtcDateTime > PortalStale =>
                new HealthCheck(name, HealthLevel.Warning, Loc.F("Last synced at {0}.", last.ToLocalTime().ToString("g", CultureInfo.CurrentCulture))),
            _ => new HealthCheck(name, HealthLevel.Good, i.PortalLastSynced is { } synced
                ? Loc.F("Synced at {0}.", synced.ToLocalTime().ToString("t", CultureInfo.CurrentCulture))
                : Loc.T("Synced.")),
        };
    }

    /// <summary>A size in MB or GB, as people read it.</summary>
    public static string Size(long bytes) => bytes >= 1024L * 1024 * 1024
        ? (bytes / (1024.0 * 1024 * 1024)).ToString("0.0", CultureInfo.CurrentCulture) + " GB"
        : (bytes / (1024 * 1024)).ToString(CultureInfo.CurrentCulture) + " MB";
}
