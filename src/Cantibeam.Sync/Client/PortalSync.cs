using Cantibeam.Sync.Contracts;

namespace Cantibeam.Sync.Client;

/// <summary>Where the app's link with the portal stands.</summary>
public enum SyncStatus
{
    /// <summary>No portal linked.</summary>
    NotLinked,

    /// <summary>A sync is running.</summary>
    Syncing,

    /// <summary>The last sync went well.</summary>
    Synced,

    /// <summary>The last sync failed; it is tried again at the next interval.</summary>
    Failed,
}

/// <summary>
/// Keeps the app in step with the portal: a sync on start and then every <see cref="Interval"/>, one at a time.
/// Reports its status for the status bar. Never throws from the background loop.
/// </summary>
public sealed class PortalSync : IAsyncDisposable
{
    /// <summary>The time between automatic syncs.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(10);

    private readonly Func<SyncEngine?> _engine;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _running = new(1, 1);
    private CancellationTokenSource? _loop;
    private Task? _loopTask;

    /// <param name="engine">The engine for the current link, or null when the app is not linked.</param>
    public PortalSync(Func<SyncEngine?> engine, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(engine);
        _engine = engine;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>Raised after every status change (on a background thread).</summary>
    public event EventHandler? StatusChanged;

    /// <summary>Raised after a sync changed songs or files on this computer.</summary>
    public event EventHandler<SyncReport>? LibraryChanged;

    /// <summary>Raised when the portal no longer accepts the link (removed there).</summary>
    public event EventHandler? Unlinked;

    public SyncStatus Status { get; private set; } = SyncStatus.NotLinked;

    /// <summary>When the last sync finished well.</summary>
    public DateTimeOffset? LastSynced { get; private set; }

    /// <summary>Why the last sync failed.</summary>
    public string? LastError { get; private set; }

    /// <summary>Starts syncing now and then every <see cref="Interval"/>.</summary>
    public void Start()
    {
        Stop();
        _loop = new CancellationTokenSource();
        var token = _loop.Token;
        _loopTask = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(Interval, _clock);
            do
            {
                await SyncNowAsync(token).ConfigureAwait(false);
            }
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false));
        }, token).ContinueWith(_ => { }, TaskScheduler.Default);
    }

    /// <summary>Stops the automatic syncs; a sync that is running is cancelled but not waited for (see <see cref="StopAsync"/>).</summary>
    public void Stop()
    {
        _loop?.Cancel();
        _loop?.Dispose();
        _loop = null;
    }

    /// <summary>Stops the automatic syncs and waits until a running one has ended, so what it uses can be closed.</summary>
    public async Task StopAsync()
    {
        Stop();
        if (_loopTask is { } loop)
        {
            await loop.ConfigureAwait(false);
        }
    }

    /// <summary>Syncs now (unless a sync is already running, then waits for it). Returns the report, or null when it failed or there is no link.</summary>
    public async Task<SyncReport?> SyncNowAsync(CancellationToken cancellationToken = default)
    {
        var engine = _engine();
        if (engine is null)
        {
            SetStatus(SyncStatus.NotLinked, null);
            return null;
        }

        await _running.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            SetStatus(SyncStatus.Syncing, null);
            var report = await engine.RunAsync(cancellationToken).ConfigureAwait(false);
            LastSynced = _clock.GetUtcNow();
            SetStatus(SyncStatus.Synced, null);
            if (report.ChangedLocally)
            {
                LibraryChanged?.Invoke(this, report);
            }

            return report;
        }
        catch (PortalClientException ex) when (ex.Failure == PortalFailure.Unlinked)
        {
            SetStatus(SyncStatus.NotLinked, ex.Message);
            Unlinked?.Invoke(this, EventArgs.Empty);
            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            SetStatus(LastSynced is null ? SyncStatus.Failed : SyncStatus.Synced, null);
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Anything else (a full disk, a damaged database, a bug): report it and try again at the next interval,
            // rather than end the background loop.
            SetStatus(SyncStatus.Failed, ex.Message);
            return null;
        }
        finally
        {
            _running.Release();
        }
    }

    /// <summary>
    /// The final schedule for <paramref name="today"/>, to offer when the app starts; null when there is none, no
    /// link, or the portal cannot be reached.
    /// </summary>
    public static async Task<ScheduleSummaryDto?> TodaysScheduleAsync(PortalClient? client, DateOnly today, CancellationToken cancellationToken = default)
    {
        if (client is not { IsLinked: true })
        {
            return null;
        }

        try
        {
            return (await client.ListSchedulesAsync(today, today, includeDrafts: false, cancellationToken).ConfigureAwait(false))
                .Where(s => s.Status == ScheduleStatus.Final)
                .OrderByDescending(s => s.Modified)
                .FirstOrDefault();
        }
        catch (PortalClientException)
        {
            return null;
        }
    }

    /// <summary>
    /// Downloads a schedule into <paramref name="folder"/> as "yyyy-MM-dd Title.cbschedule" (numbered when that
    /// name is taken by another file) and returns the file's path. <paramref name="progress"/> hears how much has come in.
    /// </summary>
    public static async Task<string> DownloadScheduleAsync(PortalClient client, ScheduleSummaryDto schedule, string folder, IProgress<DownloadProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(schedule);
        Directory.CreateDirectory(folder);
        var stem = SafeFileName($"{schedule.Date:yyyy-MM-dd} {schedule.Title}");
        var path = Path.Combine(folder, stem + Core.Schedules.ScheduleFile.Extension);
        for (var n = 2; File.Exists(path) && n < 1000; n++)
        {
            path = Path.Combine(folder, $"{stem} ({n}){Core.Schedules.ScheduleFile.Extension}");
        }

        var temp = path + ".cbdownload";
        try
        {
            await using (var output = File.Create(temp))
            {
                await client.DownloadScheduleAsync(schedule.Id, output, progress, cancellationToken).ConfigureAwait(false);
            }

            File.Move(temp, path);
            return path;
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    /// <summary>A file name made safe for Windows and Linux.</summary>
    public static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars().Concat(['<', '>', ':', '"', '/', '\\', '|', '?', '*']).ToHashSet();
        var clean = new string([.. (name ?? string.Empty).Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c)]).Trim().TrimEnd('.');
        if (clean.Length > 120)
        {
            clean = clean[..120].TrimEnd();
        }

        return clean.Length == 0 ? "schedule" : clean;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _running.Dispose();
    }

    private void SetStatus(SyncStatus status, string? error)
    {
        Status = status;
        LastError = error;
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }
}
