using Cantibeam.Sync.Client;
using Cantibeam.Sync.Contracts;

namespace Cantibeam.Mobile.Ui.Services;

/// <summary>
/// The app's link with a portal: which portal, the tokens (kept in the phone's protected storage) and the client the
/// pages use. One per app.
/// </summary>
public sealed class MobileSession(IMobilePlatform platform, HttpClient http, MobileText text) : IPortalTokenStore, IDisposable
{
    /// <summary>The portal most churches use; shown as the address to start from.</summary>
    public const string DefaultPortal = "https://portal.cantibeam.com";

    private const string PortalKey = "cantibeam.portal";
    private const string TokenKey = "cantibeam.refresh";
    private const string LanguageKey = "cantibeam.language";
    private const string SheetKey = "cantibeam.sheet";

    private readonly SemaphoreSlim _starting = new(1, 1);
    private PortalClient? _portal;
    private bool _started;

    /// <summary>The client of the member API; null while the app is not linked.</summary>
    public MemberClient? Client { get; private set; }

    /// <summary>The client of the chat; null while the app is not linked.</summary>
    public ChatClient? Chat { get; private set; }

    /// <summary>Raised when the app became linked or unlinked; the menu shows only while it is linked.</summary>
    public event Action? Changed;

    /// <summary>The portal's address as it was entered; the default until one is.</summary>
    public string PortalText { get; private set; } = DefaultPortal;

    /// <summary>Who uses the app, once the overview was read.</summary>
    public MemberProfileDto? Profile { get; private set; }

    /// <summary>True while the app is linked to a portal.</summary>
    public bool IsLinked => Client?.IsLinked == true;

    /// <inheritdoc />
    public string? RefreshToken { get; private set; }

    /// <summary>Reads the stored link, once; pages call it before anything else.</summary>
    public async Task StartAsync()
    {
        if (_started)
        {
            return;
        }

        await _starting.WaitAsync();
        try
        {
            if (_started)
            {
                return;
            }

            // The member's language on the portal, remembered from the last time; the phone's until the app is linked.
            text.Use(await platform.ReadAsync(LanguageKey) ?? platform.Language);
            var stored = await platform.ReadAsync(PortalKey);
            RefreshToken = await platform.ReadAsync(TokenKey);
            if (PortalClient.ParsePortal(stored) is { } portal)
            {
                PortalText = stored!;
                if (!string.IsNullOrEmpty(RefreshToken))
                {
                    Open(portal);
                }
            }

            if (string.IsNullOrEmpty(RefreshToken))
            {
                // Nothing of a member stays on a phone that is not linked, whatever ended the link.
                await WipeAsync();
            }

            _started = true;
        }
        finally
        {
            _starting.Release();
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// Links the app to the portal at <paramref name="address"/>: the phone's browser opens the portal to sign in
    /// and approve. Throws <see cref="PortalClientException"/> when the address is no portal address, the person
    /// cancels or the portal refuses.
    /// </summary>
    public async Task LinkAsync(string? address, CancellationToken cancellationToken = default)
    {
        var portal = PortalClient.ParsePortal(address)
                     ?? throw new PortalClientException(PortalFailure.Refused, "Enter the address of your portal, such as portal.cantibeam.com.");
        var attempt = MobileLinker.Begin(portal, platform.DeviceName);
        var callback = await platform.SignInAsync(attempt.Authorize, new Uri(MemberApi.MobileRedirect), cancellationToken)
                       ?? throw new PortalClientException(PortalFailure.Refused, "Linking was cancelled in the browser.");
        var tokens = await MobileLinker.CompleteAsync(http, attempt, MobileLinker.AnswerOf(callback), cancellationToken);
        PortalText = address!.Trim();
        await platform.WriteAsync(PortalKey, PortalText);
        Open(portal);
        await Client!.AcceptTokensAsync(tokens, cancellationToken);
        Changed?.Invoke();
    }

    /// <summary>
    /// Unlinks the app on the portal and forgets the link here. The link is forgotten here also when the portal
    /// cannot be reached; it then stays listed under Linked apps on the portal until it is removed there.
    /// </summary>
    public async Task SignOutAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (Client is { } client)
            {
                await client.UnlinkAsync(cancellationToken);
            }
        }
        catch (PortalClientException)
        {
            // Signing out must always work on the phone itself.
        }
        finally
        {
            await ForgetAsync();
        }
    }

    /// <summary>Forgets a link the portal no longer accepts; the portal's address stays, to link again.</summary>
    public async Task ForgetAsync()
    {
        await SaveAsync(null);
        _portal?.Dispose();
        _portal = null;
        Client = null;
        Chat = null;
        Profile = null;
        Changed?.Invoke();
    }

    /// <summary>Notes who uses the app, and follows the language the portal uses for them.</summary>
    public async Task RememberAsync(MemberProfileDto profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        Profile = profile;
        if (text.Language != profile.Language)
        {
            text.Use(profile.Language);
            await platform.WriteAsync(LanguageKey, text.Language);
        }
    }

    /// <summary>How many schedules the phone keeps to read without a connection: the ones opened last.</summary>
    public const int KeptSchedules = 8;

    private const string KeptKey = "cantibeam.kept";

    /// <summary>
    /// A schedule from the portal, kept on the phone for when there is no connection; without one, the schedule as
    /// it was when the phone last read it (<c>Kept</c> is then true). Throws as the client does when there is
    /// neither.
    /// </summary>
    public async Task<(MemberScheduleDetailDto Schedule, bool Kept)> ScheduleAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var kept = await KeptAsync(id);
        // With a copy to show instead, a weak signal is not waited out: during a service that would be a blank screen.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (kept is not null)
        {
            limit.CancelAfter(KeptWait);
        }

        try
        {
            var read = await Client!.ScheduleAsync(id, limit.Token);
            await KeepAsync(read);
            return (read, false);
        }
        catch (Exception ex) when (kept is not null && IsOffline(ex, cancellationToken))
        {
            return (kept, true);
        }
    }

    /// <summary>How long the phone waits for the portal when it has a kept copy to show instead.</summary>
    public TimeSpan KeptWait { get; set; } = TimeSpan.FromSeconds(6);

    /// <summary>
    /// Asks the portal for what a page lists. While the phone keeps schedules to read, a portal that cannot be
    /// reached, or does not answer within <see cref="KeptWait"/>, gives <c>Offline</c> instead of a failure, so the
    /// page can show <see cref="KeptAsync()"/>.
    /// </summary>
    public async Task<(T? Answer, bool Offline)> OrKeptAsync<T>(Func<CancellationToken, Task<T>> ask, CancellationToken cancellationToken = default)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(ask);
        var hasKept = (await KeptIdsAsync()).Count > 0;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (hasKept)
        {
            limit.CancelAfter(KeptWait);
        }

        try
        {
            return (await ask(limit.Token), false);
        }
        catch (Exception ex) when (hasKept && IsOffline(ex, cancellationToken))
        {
            return (null, true);
        }
    }

    /// <summary>The schedules the phone keeps to read without a connection, soonest first.</summary>
    public async Task<IReadOnlyList<MemberScheduleDto>> KeptAsync()
    {
        var list = new List<MemberScheduleDto>();
        foreach (var id in await KeptIdsAsync())
        {
            if (await KeptAsync(id) is { } s)
            {
                list.Add(new MemberScheduleDto(s.Id, s.Date, s.Title, s.Status, s.Items.Count, null));
            }
        }

        return [.. list.OrderBy(s => s.Date)];
    }

    private async Task<MemberScheduleDetailDto?> KeptAsync(Guid id)
    {
        if (await platform.ReadFileAsync(FileOf(id)) is not { } kept)
        {
            return null;
        }

        try
        {
            return System.Text.Json.JsonSerializer.Deserialize(kept, MemberJsonContext.Default.MemberScheduleDetailDto);
        }
        catch (System.Text.Json.JsonException)
        {
            return null; // A file that was cut off: as if nothing was kept.
        }
    }

    // No connection, or none worth waiting for; not the page itself giving up.
    private static bool IsOffline(Exception ex, CancellationToken cancellationToken) =>
        ex is HttpRequestException or PortalClientException { Failure: PortalFailure.Unreachable }
        || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested);

    /// <summary>Keeps a schedule the app just read or changed, for reading without a connection.</summary>
    public async Task KeepAsync(MemberScheduleDetailDto schedule)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        await platform.WriteFileAsync(FileOf(schedule.Id), System.Text.Json.JsonSerializer.Serialize(schedule, MemberJsonContext.Default.MemberScheduleDetailDto));
        var ids = await KeptIdsAsync();
        ids.Remove(schedule.Id);
        ids.Add(schedule.Id);
        while (ids.Count > KeptSchedules)
        {
            await platform.WriteFileAsync(FileOf(ids[0]), null);
            ids.RemoveAt(0);
        }

        await platform.WriteAsync(KeptKey, string.Join(';', ids.Select(i => i.ToString("N"))));
    }

    private async Task<List<Guid>> KeptIdsAsync() =>
        [.. (await platform.ReadAsync(KeptKey) ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(t => Guid.TryParseExact(t, "N", out var id) ? id : Guid.Empty).Where(i => i != Guid.Empty).Distinct()];

    private static string FileOf(Guid id) => "schedule-" + id.ToString("N") + ".json";

    private SheetViews? _sheets;

    /// <summary>How this musician reads the chords of a song; see <see cref="SheetView"/>.</summary>
    public async Task<SheetView> SheetAsync(Guid? song) =>
        (_sheets ??= SheetViews.Read(await platform.ReadAsync(SheetKey))).Of(song);

    /// <summary>Keeps how this musician reads the chords of a song, on this phone.</summary>
    public async Task KeepSheetAsync(Guid? song, SheetView view)
    {
        _sheets ??= SheetViews.Read(await platform.ReadAsync(SheetKey));
        _sheets.Keep(song, view);
        await platform.WriteAsync(SheetKey, _sheets.Write());
    }

    /// <summary>An address on the portal's own pages, to open in the browser.</summary>
    public Uri? PortalPage(string path) => Client is { } client ? new Uri(client.Portal, path.TrimStart('/')) : null;

    /// <inheritdoc />
    public async Task SaveAsync(string? refreshToken, CancellationToken cancellationToken = default)
    {
        RefreshToken = refreshToken;
        await platform.WriteAsync(TokenKey, refreshToken);
        if (refreshToken is null)
        {
            // The portal refused the link (it was removed there), or the member signed out: what belonged to the
            // member goes at once, also when this was found out in the background with the app closed.
            await WipeAsync();
        }
    }

    // Removes what the phone kept of the member who was linked.
    private async Task WipeAsync()
    {
        await platform.WriteAsync(ChatSession.KeyName, null); // The chat key belongs to the member who was linked.
        await platform.WriteAsync(ChatSession.CodesName, null); // And the security codes seen are of that member's chats.
        await platform.WriteAsync(MobileNews.OnKey, null); // And so do the notifications.
        await platform.WriteAsync(MobileNews.SeenKey, null);
        foreach (var kept in await KeptIdsAsync())
        {
            await platform.WriteFileAsync(FileOf(kept), null); // The schedules kept for reading belong to that member's church.
        }

        await platform.WriteAsync(KeptKey, null);
    }

    public void Dispose()
    {
        _portal?.Dispose();
        _starting.Dispose();
    }

    private void Open(Uri portal)
    {
        _portal?.Dispose();
        _portal = MemberClient.ForMobile(http, portal, this);
        Client = new MemberClient(_portal);
        Chat = new ChatClient(_portal);
    }
}
