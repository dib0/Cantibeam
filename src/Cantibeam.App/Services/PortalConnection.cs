using Cantibeam.Core.Settings;
using Cantibeam.Sync.Client;
using Cantibeam.Sync.Contracts;

namespace Cantibeam.App.Services;

/// <summary>
/// The app's link with a Cantibeam Portal: the address and token in the settings, the API client, and the sync
/// that runs on start and every ten minutes. Schedules are only sent when the user asks for it.
/// </summary>
public sealed class PortalConnection : IPortalTokenStore, IDisposable
{
    private readonly AppServices _services;
    private readonly HttpClient _http;
    private PortalClient? _client;

    /// <param name="handler">Sends the requests; tests pass a fake. Null for the normal network.</param>
    public PortalConnection(AppServices services, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
        // Library files can be large: give a single request time, the sync itself can be stopped.
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = TimeSpan.FromMinutes(10);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Cantibeam/" + (typeof(PortalConnection).Assembly.GetName().Version?.ToString(3) ?? "1.0"));
        _client = CreateClient(services.Settings.PortalAddress);
        Sync = new PortalSync(() => _client is { IsLinked: true } client ? Engine(client) : null);
        Sync.Unlinked += (_, _) => Unlinked?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Raised when the portal no longer accepts this app.</summary>
    public event EventHandler? Unlinked;

    /// <summary>Runs the syncs and reports how they went.</summary>
    public PortalSync Sync { get; }

    /// <summary>The API client while a portal is linked; null otherwise.</summary>
    public PortalClient? Client => _client is { IsLinked: true } ? _client : null;

    /// <summary>The address of the linked portal (or the last one used).</summary>
    public string? Address => _services.Settings.PortalAddress;

    public bool IsLinked => Client is not null;

    /// <summary>The folder schedules from the portal are saved in.</summary>
    public string DownloadFolder => _services.Settings.PortalDownloadFolderOrDefault;

    /// <summary>How many schedules from the portal are remembered for saving back.</summary>
    internal const int RememberedSchedules = 50;

    private static StringComparison PathComparison => OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    /// <summary>The portal schedule a local schedule file came from, or null.</summary>
    public PortalScheduleLink? ScheduleFor(string? path) =>
        string.IsNullOrEmpty(path) ? null : _services.Settings.PortalSchedules.LastOrDefault(l => string.Equals(l.Path, Path.GetFullPath(path), PathComparison));

    /// <summary>Downloads a schedule into the download folder and remembers where it came from. Returns the file.</summary>
    public async Task<string> DownloadScheduleAsync(ScheduleSummaryDto schedule, IProgress<DownloadProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        var client = Client ?? throw new PortalClientException(PortalFailure.Unlinked, "This app is not linked to a portal.");
        var path = await PortalSync.DownloadScheduleAsync(client, schedule, DownloadFolder, progress, cancellationToken).ConfigureAwait(false);
        await RememberAsync(path, schedule).ConfigureAwait(false);
        return path;
    }

    /// <summary>
    /// Saves the schedule file <paramref name="file"/> (a copy of <paramref name="path"/> with its media inside) over
    /// the portal schedule that <paramref name="path"/> came from. Throws <see cref="PortalClientException"/>, with
    /// <see cref="PortalFailure.Changed"/> when someone changed it on the portal in the meantime, and with status
    /// <see cref="PortalClient.ReadyStatus"/> when it is ready there and <paramref name="reopen"/> is not set.
    /// </summary>
    public async Task<ScheduleSummaryDto> SaveScheduleAsync(string path, string file, bool reopen = false, CancellationToken cancellationToken = default)
    {
        var client = Client ?? throw new PortalClientException(PortalFailure.Unlinked, "This app is not linked to a portal.");
        var link = ScheduleFor(path) ?? throw new InvalidOperationException("This schedule did not come from the portal.");
        var saved = await client.ReplaceScheduleAsync(link.Id, link.Version, () => File.OpenRead(file), reopen, cancellationToken).ConfigureAwait(false);
        await RememberAsync(path, saved).ConfigureAwait(false);
        return saved;
    }

    /// <summary>Sends a schedule file as a new draft and remembers that <paramref name="path"/> is now that draft.</summary>
    public async Task<ScheduleSummaryDto> SendScheduleAsync(string? path, string file, DateOnly date, string title, CancellationToken cancellationToken = default)
    {
        var client = Client ?? throw new PortalClientException(PortalFailure.Unlinked, "This app is not linked to a portal.");
        var sent = await client.UploadScheduleAsync(() => File.OpenRead(file), date, title, cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(path))
        {
            await RememberAsync(path, sent).ConfigureAwait(false);
        }

        return sent;
    }

    private async Task RememberAsync(string path, ScheduleSummaryDto schedule)
    {
        var full = Path.GetFullPath(path);
        var list = _services.Settings.PortalSchedules;
        list.RemoveAll(l => string.Equals(l.Path, full, PathComparison));
        list.Add(new PortalScheduleLink { Path = full, Id = schedule.Id, Version = schedule.Version, Title = schedule.Title, Date = schedule.Date });
        if (list.Count > RememberedSchedules)
        {
            list.RemoveRange(0, list.Count - RememberedSchedules);
        }

        await _services.SaveSettingsAsync().ConfigureAwait(false);
    }

    string? IPortalTokenStore.RefreshToken => _services.Settings.PortalTokenValue;

    async Task IPortalTokenStore.SaveAsync(string? refreshToken, CancellationToken cancellationToken)
    {
        _services.Settings.PortalTokenValue = refreshToken;
        await _services.SaveSettingsAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Links this app to the portal at <paramref name="address"/>: the browser asks the user to sign in and
    /// approve. Returns what the portal knows about the link. Throws <see cref="PortalClientException"/>.
    /// </summary>
    public async Task<LinkInfoDto> LinkAsync(Uri address, Func<Uri, Task> openBrowser, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(address);
        address = PortalClient.NormalisePortal(address);
        Sync.Stop();
        var tokens = await new PortalLinker(_http).LinkAsync(address, Environment.MachineName, openBrowser, cancellationToken).ConfigureAwait(false);

        // A new link (perhaps to another portal or organisation) starts the sync afresh. The old client is left
        // to the garbage collector rather than disposed: a stopped sync may still be finishing a request with it.
        ResetSyncState();
        _services.Settings.PortalAddress = address.AbsoluteUri;
        var client = CreateClient(address.AbsoluteUri)!;
        _client = client;
        await client.AcceptTokensAsync(tokens, cancellationToken).ConfigureAwait(false);
        var info = await client.GetLinkAsync(cancellationToken).ConfigureAwait(false);
        Sync.Start();
        return info;
    }

    /// <summary>Removes the link here and, when it can be reached, on the portal.</summary>
    public async Task UnlinkAsync(CancellationToken cancellationToken = default)
    {
        Sync.Stop();
        if (_client is not null)
        {
            await _client.UnlinkAsync(cancellationToken).ConfigureAwait(false);
        }

        ResetSyncState();

        _services.Settings.PortalTokenValue = null;
        await _services.SaveSettingsAsync().ConfigureAwait(false);
        await Sync.SyncNowAsync(cancellationToken).ConfigureAwait(false); // Reports Not linked.
    }

    /// <summary>Starts syncing on start and every ten minutes, when linked.</summary>
    public void Start()
    {
        if (IsLinked)
        {
            Sync.Start();
        }
    }

    /// <summary>
    /// Stops the syncs and waits (up to 10 seconds) for a running one to end, so the song database and data
    /// folder are not closed under it. The sync works on the thread pool, so waiting here cannot block it.
    /// </summary>
    public void Dispose()
    {
        try
        {
            Sync.StopAsync().Wait(TimeSpan.FromSeconds(10));
        }
        catch (AggregateException)
        {
            // The loop ended with an error: it is stopped all the same.
        }

        _http.Dispose();
    }

    private string StatePath => _services.Paths.PortalSyncStateFile;

    private SyncEngine Engine(PortalClient client) =>
        new(client, _services.Songs, _services.Paths.BiblesDirectory, _services.Paths.MediaDirectory, StatePath);

    // Forgets what was synced, so the next sync compares everything (nothing is deleted by it).
    private void ResetSyncState()
    {
        if (File.Exists(StatePath))
        {
            File.Delete(StatePath);
        }
    }

    private PortalClient? CreateClient(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && PortalClient.ParsePortal(uri.AbsoluteUri) is { } portal
            ? new PortalClient(_http, portal, this)
            : null;
}
