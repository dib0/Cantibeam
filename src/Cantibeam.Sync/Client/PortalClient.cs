using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Cantibeam.Sync.Contracts;

namespace Cantibeam.Sync.Client;

/// <summary>Where the app keeps its refresh token (protected on disk by the caller).</summary>
public interface IPortalTokenStore
{
    /// <summary>The refresh token, or null when the app is not linked.</summary>
    string? RefreshToken { get; }

    /// <summary>Stores a new refresh token (they rotate at every use), or null to forget the link.</summary>
    Task SaveAsync(string? refreshToken, CancellationToken cancellationToken = default);
}

/// <summary>Why a portal call failed.</summary>
public enum PortalFailure
{
    /// <summary>The portal could not be reached or answered with a server error: try again later.</summary>
    Unreachable,

    /// <summary>The link was removed (on the portal, or the token was refused): link again.</summary>
    Unlinked,

    /// <summary>The portal refused the request (not found, not allowed, invalid).</summary>
    Refused,

    /// <summary>Someone changed or is editing the same thing on the portal: the request was refused to keep their work.</summary>
    Changed,
}

/// <summary>A portal call that did not work.</summary>
public sealed class PortalClientException : Exception
{
    public PortalClientException()
    {
    }

    public PortalClientException(string message)
        : base(message)
    {
    }

    public PortalClientException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public PortalClientException(PortalFailure failure, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Failure = failure;
    }

    public PortalFailure Failure { get; }

    /// <summary>The HTTP status of the portal's answer; 0 when there was none.</summary>
    public int Status { get; init; }
}

/// <summary>
/// The desktop app's side of the sync API. Keeps a short-lived access token in memory and gets a new one with the
/// stored refresh token when needed; a refused refresh means the link is gone (<see cref="PortalFailure.Unlinked"/>).
/// </summary>
public sealed class PortalClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly IPortalTokenStore _tokens;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _refreshing = new(1, 1);
    private readonly string _clientId;
    private string? _accessToken;
    private DateTimeOffset _accessExpires;

    /// <param name="http">Sends the requests; its base address is not used.</param>
    /// <param name="portal">The portal's address, such as https://portal.cantibeam.com/.</param>
    /// <param name="clientId">The OAuth client the tokens belong to: the desktop app's unless given (the mobile app gives its own).</param>
    public PortalClient(HttpClient http, Uri portal, IPortalTokenStore tokens, TimeProvider? clock = null, string clientId = SyncApi.DesktopClientId)
    {
        ArgumentException.ThrowIfNullOrEmpty(clientId);
        _clientId = clientId;
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(tokens);
        _http = http;
        Portal = NormalisePortal(portal);
        _tokens = tokens;
        _clock = clock ?? TimeProvider.System;
    }

    public void Dispose() => _refreshing.Dispose();

    /// <summary>The portal's address, ending in a slash.</summary>
    public Uri Portal { get; }

    /// <summary>True while a refresh token is stored.</summary>
    public bool IsLinked => !string.IsNullOrEmpty(_tokens.RefreshToken);

    /// <summary>
    /// The portal address as typed by a user: https is assumed when no scheme is given; http is allowed (for a
    /// portal on the local network). Throws <see cref="ArgumentException"/> for anything else.
    /// </summary>
    public static Uri NormalisePortal(Uri? portal)
    {
        ArgumentNullException.ThrowIfNull(portal);
        if (!portal.IsAbsoluteUri || portal.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(portal.Query) || !string.IsNullOrEmpty(portal.UserInfo))
        {
            throw new ArgumentException("The portal address must be an http or https address without query.", nameof(portal));
        }

        var text = portal.GetLeftPart(UriPartial.Path);
        return new Uri(text.EndsWith('/') ? text : text + "/");
    }

    /// <summary>Reads a portal address typed by a user ("portal.example.org" becomes https://portal.example.org/); null when it is not one.</summary>
    public static Uri? ParsePortal(string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (!text.Contains("://", StringComparison.Ordinal))
        {
            text = "https://" + text;
        }

        try
        {
            return Uri.TryCreate(text, UriKind.Absolute, out var uri) ? NormalisePortal(uri) : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    public Task<LinkInfoDto> GetLinkAsync(CancellationToken cancellationToken = default) =>
        SendAsync(() => new HttpRequestMessage(HttpMethod.Get, Api("link")), r => JsonAsync(r, SyncJsonContext.Default.LinkInfoDto, cancellationToken), cancellationToken);

    /// <summary>Removes the link on the portal and forgets the token here. Forgets it also when the portal cannot be reached.</summary>
    public async Task UnlinkAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (IsLinked)
            {
                await SendAsync(() => new HttpRequestMessage(HttpMethod.Delete, Api("link")), _ => Task.FromResult(true), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (PortalClientException)
        {
            // Unlinked here in any case; an owner can remove a stale link on the portal.
        }
        finally
        {
            _accessToken = null;
            await _tokens.SaveAsync(null, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Forgets the tokens here, without telling the portal.</summary>
    internal async Task ForgetAsync(CancellationToken cancellationToken)
    {
        _accessToken = null;
        await _tokens.SaveAsync(null, cancellationToken).ConfigureAwait(false);
    }

    public Task<SongSyncResponse> SyncSongsAsync(SongSyncRequest request, CancellationToken cancellationToken = default) =>
        SendAsync(() => new HttpRequestMessage(HttpMethod.Post, Api("sync/songs")) { Content = JsonContent.Create(request, SyncJsonContext.Default.SongSyncRequest) },
            r => JsonAsync(r, SyncJsonContext.Default.SongSyncResponse, cancellationToken), cancellationToken);

    public Task<UsageSyncResponse> SyncUsageAsync(UsageSyncRequest request, CancellationToken cancellationToken = default) =>
        SendAsync(() => new HttpRequestMessage(HttpMethod.Post, Api("sync/usage")) { Content = JsonContent.Create(request, SyncJsonContext.Default.UsageSyncRequest) },
            r => JsonAsync(r, SyncJsonContext.Default.UsageSyncResponse, cancellationToken), cancellationToken);

    public async Task<IReadOnlyList<LibraryFileDto>> ListFilesAsync(LibraryFileKind kind, CancellationToken cancellationToken = default) =>
        await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, Api("library/" + KindPath(kind))),
            r => JsonAsync(r, SyncJsonContext.Default.ListLibraryFileDto, cancellationToken), cancellationToken).ConfigureAwait(false);

    /// <summary>Downloads a library file into <paramref name="output"/>.</summary>
    public Task DownloadFileAsync(LibraryFileKind kind, string name, Stream output, CancellationToken cancellationToken = default) =>
        SendAsync(() => new HttpRequestMessage(HttpMethod.Get, Api($"library/{KindPath(kind)}/{EscapePath(kind, name)}")),
            async r =>
            {
                await r.Content.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                return true;
            }, cancellationToken, HttpCompletionOption.ResponseHeadersRead);

    /// <summary>
    /// Names what a body of plain bytes is. Without a type, Android's own HTTP stack calls every body a web form
    /// ("application/x-www-form-urlencoded"), and a firewall in front of the portal then reads a picture as form
    /// fields and blocks the request.
    /// </summary>
    internal static HttpContent Binary(HttpContent content, string type = "application/octet-stream")
    {
        content.Headers.ContentType = new MediaTypeHeaderValue(type);
        return content;
    }

    /// <summary>Uploads a library file; <paramref name="openContent"/> is called again if the request has to be repeated.</summary>
    public async Task<LibraryFileDto> UploadFileAsync(LibraryFileKind kind, string name, Func<Stream> openContent, DateTimeOffset modified, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(openContent);
        var list = await SendAsync(() =>
        {
            var request = new HttpRequestMessage(HttpMethod.Put, Api($"library/{KindPath(kind)}/{EscapePath(kind, name)}")) { Content = Binary(new StreamContent(openContent())) };
            request.Headers.Add("X-Modified", modified.ToString("O", CultureInfo.InvariantCulture));
            return request;
        }, r => JsonAsync(r, SyncJsonContext.Default.ListLibraryFileDto, cancellationToken), cancellationToken).ConfigureAwait(false);
        return list.Single();
    }

    /// <summary>Deletes a library file on the portal; false when it was not there.</summary>
    public async Task<bool> DeleteFileAsync(LibraryFileKind kind, string name, CancellationToken cancellationToken = default)
    {
        try
        {
            return await SendAsync(() => new HttpRequestMessage(HttpMethod.Delete, Api($"library/{KindPath(kind)}/{EscapePath(kind, name)}")), _ => Task.FromResult(true), cancellationToken).ConfigureAwait(false);
        }
        catch (PortalClientException ex) when (ex.Failure == PortalFailure.Refused)
        {
            return false;
        }
    }

    /// <summary>The schedules from <paramref name="from"/> to <paramref name="to"/>: final ones, and drafts too when asked.</summary>
    public async Task<IReadOnlyList<ScheduleSummaryDto>> ListSchedulesAsync(DateOnly from, DateOnly to, bool includeDrafts, CancellationToken cancellationToken = default) =>
        await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, Api(string.Create(CultureInfo.InvariantCulture, $"schedules?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}&drafts={(includeDrafts ? "true" : "false")}"))),
            r => JsonAsync(r, SyncJsonContext.Default.ListScheduleSummaryDto, cancellationToken), cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Downloads a schedule as a .cbschedule file into <paramref name="output"/>. <paramref name="progress"/> hears
    /// how much has come in; the portal first puts the file together, so the first report can take a while.
    /// </summary>
    public Task DownloadScheduleAsync(Guid id, Stream output, IProgress<DownloadProgress>? progress = null, CancellationToken cancellationToken = default) =>
        SendAsync(() => new HttpRequestMessage(HttpMethod.Get, Api($"schedules/{id}/package")),
            async r =>
            {
                var total = r.Content.Headers.ContentLength;
                var input = await r.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                await using (input.ConfigureAwait(false))
                {
                    var buffer = new byte[81920];
                    long received = 0;
                    progress?.Report(new DownloadProgress(received, total));
                    int read;
                    while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                    {
                        await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                        received += read;
                        progress?.Report(new DownloadProgress(received, total));
                    }
                }

                return true;
            }, cancellationToken, HttpCompletionOption.ResponseHeadersRead);

    /// <summary>Sends a local schedule file to the portal as a new draft (only when the user asks for it).</summary>
    public Task<ScheduleSummaryDto> UploadScheduleAsync(Func<Stream> openFile, DateOnly date, string title, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(openFile);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        return SendAsync(() => new HttpRequestMessage(HttpMethod.Post, Api(string.Create(CultureInfo.InvariantCulture, $"schedules?date={date:yyyy-MM-dd}&title={Uri.EscapeDataString(title.Trim())}")))
        {
            Content = Binary(new StreamContent(openFile())),
        }, r => JsonAsync(r, SyncJsonContext.Default.ScheduleSummaryDto, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// Replaces the items of schedule <paramref name="id"/> on the portal with those of a local schedule file (only
    /// when the user asks for it). Refused with <see cref="PortalFailure.Changed"/> when it changed on the portal after
    /// <paramref name="version"/>, or someone is editing it there. A schedule that is ready on the portal is refused
    /// with status <see cref="ReadyStatus"/> unless <paramref name="reopen"/> is set: it then becomes a draft again.
    /// Returns the schedule as it is now.
    /// </summary>
    public Task<ScheduleSummaryDto> ReplaceScheduleAsync(Guid id, int version, Func<Stream> openFile, bool reopen = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(openFile);
        return SendAsync(() => new HttpRequestMessage(HttpMethod.Put, Api(string.Create(CultureInfo.InvariantCulture, $"schedules/{id}/package?version={version}{(reopen ? "&reopen=true" : string.Empty)}")))
        {
            Content = Binary(new StreamContent(openFile())),
        }, r => JsonAsync(r, SyncJsonContext.Default.ScheduleSummaryDto, cancellationToken), cancellationToken);
    }

    /// <summary>The <see cref="PortalClientException.Status"/> of a save refused because the schedule is ready on the portal.</summary>
    public const int ReadyStatus = 423;

    /// <summary>Stores the tokens of a new link (from <see cref="PortalLinker"/>).</summary>
    public async Task AcceptTokensAsync(TokenResponseDto tokens, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        _accessToken = tokens.AccessToken;
        _accessExpires = _clock.GetUtcNow().AddSeconds(Math.Max(0, tokens.ExpiresIn - 60));
        await _tokens.SaveAsync(tokens.RefreshToken, cancellationToken).ConfigureAwait(false);
    }

    // Reads a JSON answer; an empty one is as bad as an unreadable one.
    private static async Task<T> JsonAsync<T>(HttpResponseMessage response, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type, CancellationToken cancellationToken) =>
        await response.Content.ReadFromJsonAsync(type, cancellationToken).ConfigureAwait(false)
        ?? throw new PortalClientException(PortalFailure.Unreachable, "The portal sent an answer that could not be read.");

    private Uri Api(string path) => new(Portal, $"api/{SyncApi.ApiVersion}/{path}");

    private static string KindPath(LibraryFileKind kind) => kind switch
    {
        LibraryFileKind.Bible => "bible",
        LibraryFileKind.Media => "media",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static string EscapePath(LibraryFileKind kind, string name) =>
        LibraryPath.IsValid(kind, name)
            ? string.Join('/', name.Split('/').Select(Uri.EscapeDataString))
            : throw new ArgumentException("Not a valid library file name.", nameof(name));

    /// <summary>
    /// How long an ordinary call may take before it counts as not answered; null leaves that to the
    /// <see cref="HttpClient"/>. Calls that carry a file are not held to it: on a slow connection a large file
    /// simply takes long, and the <see cref="HttpClient"/>'s own, longer limit is theirs.
    /// </summary>
    public TimeSpan? RequestTimeout { get; set; }

    // A token that also ends when an ordinary call took too long; the caller's own when no limit applies.
    private CancellationTokenSource? Limit(bool large, CancellationToken cancellationToken)
    {
        if (large || RequestTimeout is not { } timeout)
        {
            return null;
        }

        var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        return limit;
    }

    // Sends with a valid access token; after a 401 gets a new token once and tries again. <paramref name="large"/>
    // marks a call that carries a file.
    internal async Task<T> SendAsync<T>(Func<HttpRequestMessage> build, Func<HttpResponseMessage, Task<T>> read, CancellationToken cancellationToken, HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead, bool large = false)
    {
        for (var attempt = 0; ; attempt++)
        {
            var token = await AccessTokenAsync(forceRefresh: attempt > 0, cancellationToken).ConfigureAwait(false);
            using var request = build();
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            HttpResponseMessage response;
            using var limit = Limit(large, cancellationToken);
            try
            {
                response = await _http.SendAsync(request, completion, limit?.Token ?? cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException ex)
            {
                throw new PortalClientException(PortalFailure.Unreachable, "The portal could not be reached.", ex);
            }
            catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw new PortalClientException(PortalFailure.Unreachable, "The portal did not answer in time.", ex);
            }

            using (response)
            {
                if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
                {
                    continue;
                }

                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    throw new PortalClientException(PortalFailure.Unlinked, "The portal no longer accepts this app.");
                }

                if ((int)response.StatusCode >= 500)
                {
                    throw new PortalClientException(PortalFailure.Unreachable, $"The portal had a problem ({(int)response.StatusCode}).");
                }

                if (!response.IsSuccessStatusCode)
                {
                    var detail = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    throw new PortalClientException(response.StatusCode == HttpStatusCode.Conflict ? PortalFailure.Changed : PortalFailure.Refused,
                        Reason(detail) ?? $"The portal refused the request ({(int)response.StatusCode}).") { Status = (int)response.StatusCode };
                }

                try
                {
                    return await read(response).ConfigureAwait(false);
                }
                catch (System.Text.Json.JsonException ex)
                {
                    throw new PortalClientException(PortalFailure.Unreachable, "The portal sent an answer that could not be read.", ex);
                }
            }
        }
    }

    // The portal's reason for a refusal: plain text, or the message of the member API's error answer. Null when the
    // answer holds none a person could read (nothing, a page, something long).
    internal static string? Reason(string? detail)
    {
        var text = detail?.Trim();
        if (string.IsNullOrEmpty(text) || text.StartsWith('<'))
        {
            return null;
        }

        if (text.StartsWith('{'))
        {
            try
            {
                text = System.Text.Json.JsonSerializer.Deserialize(text, MemberJsonContext.Default.MemberErrorDto)?.Message?.Trim();
            }
            catch (System.Text.Json.JsonException)
            {
                return null;
            }
        }

        text = text?.Trim('"');
        return string.IsNullOrEmpty(text) || text.Length > 300 ? null : text;
    }

    private async Task<string> AccessTokenAsync(bool forceRefresh, CancellationToken cancellationToken)
    {
        await _refreshing.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!forceRefresh && _accessToken is not null && _clock.GetUtcNow() < _accessExpires)
            {
                return _accessToken;
            }

            var refresh = _tokens.RefreshToken;
            if (string.IsNullOrEmpty(refresh))
            {
                throw new PortalClientException(PortalFailure.Unlinked, "This app is not linked to a portal.");
            }

            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = refresh,
                ["client_id"] = _clientId,
            });
            HttpResponseMessage response;
            using var limit = Limit(large: false, cancellationToken);
            try
            {
                response = await _http.PostAsync(new Uri(Portal, "oauth/token"), content, limit?.Token ?? cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException ex)
            {
                throw new PortalClientException(PortalFailure.Unreachable, "The portal could not be reached.", ex);
            }
            catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw new PortalClientException(PortalFailure.Unreachable, "The portal did not answer in time.", ex);
            }

            using (response)
            {
                if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
                {
                    // The refresh token was refused: the link was removed. Forget it.
                    _accessToken = null;
                    await _tokens.SaveAsync(null, cancellationToken).ConfigureAwait(false);
                    throw new PortalClientException(PortalFailure.Unlinked, "The link with the portal was removed.");
                }

                if (!response.IsSuccessStatusCode)
                {
                    throw new PortalClientException(PortalFailure.Unreachable, $"The portal had a problem ({(int)response.StatusCode}).");
                }

                var tokens = await response.Content.ReadFromJsonAsync(SyncJsonContext.Default.TokenResponseDto, cancellationToken).ConfigureAwait(false)
                             ?? throw new PortalClientException(PortalFailure.Unreachable, "The portal sent an answer that could not be read.");
                _accessToken = tokens.AccessToken;
                _accessExpires = _clock.GetUtcNow().AddSeconds(Math.Max(0, tokens.ExpiresIn - 60));
                // The portal has used the old token: keep the new one even when the sync is being stopped right now.
                await _tokens.SaveAsync(tokens.RefreshToken, CancellationToken.None).ConfigureAwait(false);
                return _accessToken;
            }
        }
        finally
        {
            _refreshing.Release();
        }
    }
}
