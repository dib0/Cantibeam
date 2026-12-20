using Cantibeam.App.Services;
using Cantibeam.Sync.Client;

namespace Cantibeam.App.Tests.Services;

/// <summary>The status-bar health light: what each part says, and what the light and its mouse-over show.</summary>
public sealed class ServiceHealthTests
{
    private static readonly DateTime Now = new(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc);

    private static readonly HealthInputs Healthy = new()
    {
        ScreenCount = 2,
        IsProjectorOpen = true,
        IsLive = true,
        RemoteWanted = true,
        RemoteRunning = true,
        FreeDiskBytes = 50L * 1024 * 1024 * 1024,
        MemoryLoad = 0.4,
        ProcessMemoryBytes = 300L * 1024 * 1024,
        PortalStatus = SyncStatus.Synced,
        PortalLastSynced = Now.AddMinutes(-5),
        Now = Now,
    };

    private static HealthCheck Check(HealthInputs inputs, string name) => ServiceHealth.Evaluate(inputs).Single(c => c.Name == name);

    [Fact]
    public void A_healthy_service_is_green_with_a_short_mouse_over()
    {
        var checks = ServiceHealth.Evaluate(Healthy);
        Assert.Equal(["Projector", "Video player", "Servers", "Disk space", "Memory", "Portal sync"], checks.Select(c => c.Name));
        Assert.All(checks, c => Assert.True(c.IsGood));
        Assert.Equal(HealthLevel.Good, ServiceHealth.Worst(checks));
        Assert.Equal("All is well: projector, video player, servers, disk space, memory and portal. Click for details.", ServiceHealth.Summary(checks));
        Assert.Equal("Shown; 2 screens connected.", checks[0].Message);
        Assert.Equal("Responds.", checks[1].Message);
        Assert.Equal((HealthLevel.Good, "Sent over NDI."), (Check(Healthy with { ScreenCount = 1, IsProjectorOverNdi = true }, "Projector").Level, Check(Healthy with { IsProjectorOverNdi = true }, "Projector").Message));
        Assert.Equal("Running.", checks[2].Message);
        Assert.StartsWith("50", checks[3].Message, StringComparison.Ordinal);
        Assert.EndsWith(" GB free.", checks[3].Message, StringComparison.Ordinal);
        Assert.Equal("40% in use; Cantibeam uses 300 MB.", checks[4].Message);
        Assert.StartsWith("Synced at ", checks[5].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_projector()
    {
        Assert.Equal(HealthLevel.Problem, Check(Healthy with { IsProjectorOpen = false }, "Projector").Level);
        Assert.Equal(HealthLevel.Warning, Check(Healthy with { IsProjectorOpen = false, IsProjectorOff = true }, "Projector").Level);
        Assert.Equal((HealthLevel.Good, "Not shown; nothing is live."), Check(Healthy with { IsProjectorOpen = false, IsLive = false }, "Projector") is var c ? (c.Level, c.Message) : default);
        Assert.Equal(HealthLevel.Warning, Check(Healthy with { ScreenCount = 1 }, "Projector").Level);
    }

    [Fact]
    public void The_video_player()
    {
        var slow = Check(Healthy with { MediaBusyFor = TimeSpan.FromSeconds(4) }, "Video player");
        Assert.Equal((HealthLevel.Warning, "Busy with one step for 4 seconds; it is replaced if it does not respond."), (slow.Level, slow.Message));
        var restarted = Check(Healthy with { MediaRestartedAt = Now.AddMinutes(-2) }, "Video player");
        Assert.Equal(HealthLevel.Warning, restarted.Level);
        Assert.StartsWith("It stopped responding and was started again at ", restarted.Message, StringComparison.Ordinal);
        Assert.True(Check(Healthy with { MediaRestartedAt = Now.AddMinutes(-11) }, "Video player").IsGood);
    }

    [Fact]
    public void The_servers()
    {
        var down = Check(Healthy with { RemoteRunning = false, McpWanted = true }, "Servers");
        Assert.Equal(HealthLevel.Problem, down.Level);
        Assert.Equal("The lyrics page and remote are not running. The connection for AI assistants is not running. Check the ports in Options > Network.", down.Message);
        Assert.Equal("None turned on.", Check(Healthy with { RemoteWanted = false }, "Servers").Message);
        Assert.True(Check(Healthy with { McpWanted = true, McpRunning = true }, "Servers").IsGood);
    }

    [Fact]
    public void Disk_space_and_memory()
    {
        Assert.Equal(HealthLevel.Warning, Check(Healthy with { FreeDiskBytes = ServiceHealth.DiskWarningBytes - 1 }, "Disk space").Level);
        var full = Check(Healthy with { FreeDiskBytes = 100L * 1024 * 1024 }, "Disk space");
        Assert.Equal((HealthLevel.Problem, "Only 100 MB free: recordings, backups and saving may fail. Free up space."), (full.Level, full.Message));
        Assert.Equal("Unknown.", Check(Healthy with { FreeDiskBytes = null }, "Disk space").Message);

        Assert.Equal(HealthLevel.Warning, Check(Healthy with { MemoryLoad = 0.9 }, "Memory").Level);
        var memory = Check(Healthy with { MemoryLoad = 0.97 }, "Memory");
        Assert.Equal((HealthLevel.Problem, "The computer's memory is 97% full (Cantibeam uses 300 MB). Close other programs."), (memory.Level, memory.Message));
        Assert.Equal("Cantibeam uses 300 MB.", Check(Healthy with { MemoryLoad = null }, "Memory").Message);
    }

    [Fact]
    public void The_portal_sync()
    {
        Assert.Equal("Not linked.", Check(Healthy with { PortalStatus = SyncStatus.NotLinked }, "Portal sync").Message);
        Assert.Equal("Syncing...", Check(Healthy with { PortalStatus = SyncStatus.Syncing }, "Portal sync").Message);
        Assert.Equal("Synced.", Check(Healthy with { PortalLastSynced = null }, "Portal sync").Message);
        var failed = Check(Healthy with { PortalStatus = SyncStatus.Failed, PortalError = "Timed out" }, "Portal sync");
        Assert.Equal((HealthLevel.Warning, "The last sync failed (Timed out); it is tried again in 10 minutes."), (failed.Level, failed.Message));
        Assert.Equal("The last sync failed; it is tried again in 10 minutes.", Check(Healthy with { PortalStatus = SyncStatus.Failed }, "Portal sync").Message);
        var stale = Check(Healthy with { PortalLastSynced = Now.AddHours(-3) }, "Portal sync");
        Assert.Equal(HealthLevel.Warning, stale.Level);
        Assert.StartsWith("Last synced at ", stale.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_mouse_over_names_the_worst_first()
    {
        var checks = ServiceHealth.Evaluate(Healthy with { FreeDiskBytes = 100L * 1024 * 1024, MemoryLoad = 0.9, PortalStatus = SyncStatus.Failed });
        Assert.Equal(HealthLevel.Problem, ServiceHealth.Worst(checks));
        Assert.Equal("Needs attention now: Only 100 MB free: recordings, backups and saving may fail. Free up space. (and 2 more; click for details)", ServiceHealth.Summary(checks));

        checks = ServiceHealth.Evaluate(Healthy with { ScreenCount = 1 });
        Assert.Equal("Worth a look: Only one screen is connected: check the projector's cable and power. Click for details.", ServiceHealth.Summary(checks));

        // A standby adds its own line.
        checks = ServiceHealth.Evaluate(Healthy with { StandbyStatus = "Standby: following kerk-pc", StandbyLevel = HealthLevel.Good });
        Assert.Equal("Standby", checks[^1].Name);
        Assert.Equal(HealthLevel.Good, ServiceHealth.Worst([]));
        Assert.Equal("1.5 GB", ServiceHealth.Size(1536L * 1024 * 1024).Replace(',', '.'));
    }
}
