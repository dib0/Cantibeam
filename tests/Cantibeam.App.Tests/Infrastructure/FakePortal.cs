using System.Net;
using System.Net.Http.Json;
using Cantibeam.Sync.Contracts;

namespace Cantibeam.App.Tests;

/// <summary>
/// A Cantibeam Portal in memory, enough for the app's side: tokens that rotate, the link, empty libraries, and
/// schedules. (The real portal and the sync engine are tested together in Cantibeam.Portal.Tests.)
/// </summary>
internal sealed class FakePortal : HttpMessageHandler
{
    private int _tokens;

    public string? AccessToken { get; private set; }

    public string? RefreshToken { get; private set; }

    /// <summary>False after the owner removed the link (or the app did).</summary>
    public bool Linked { get; set; } = true;

    /// <summary>When set, every API call answers with this status.</summary>
    public HttpStatusCode? Failure { get; set; }

    public List<ScheduleSummaryDto> Schedules { get; } = [];

    /// <summary>The .cbschedule sent for any schedule download.</summary>
    public byte[] Package { get; set; } = [];

    public List<(DateOnly Date, string Title, long Size)> Uploads { get; } = [];

    /// <summary>Schedules saved over from the app: which one, the version it was based on, the file's size.</summary>
    public List<(Guid Id, int Version, long Size)> Replacements { get; } = [];

    public List<string> Calls { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        Calls.Add(request.Method + " " + path);
        if (path == "/oauth/token")
        {
            var form = (await request.Content!.ReadAsStringAsync(cancellationToken)).Split('&')
                .Select(p => p.Split('=')).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
            var ok = form["grant_type"] switch
            {
                "authorization_code" => form["code"] == "good-code" && form.ContainsKey("code_verifier"),
                "refresh_token" => Linked && form["refresh_token"] == RefreshToken,
                _ => false,
            };
            if (!ok)
            {
                return Json(HttpStatusCode.BadRequest, new TokenErrorDto("invalid_grant"), SyncJsonContext.Default.TokenErrorDto);
            }

            Linked = true;
            _tokens++;
            AccessToken = "access-" + _tokens;
            RefreshToken = "refresh-" + _tokens;
            return Json(HttpStatusCode.OK, new TokenResponseDto(AccessToken, "Bearer", 3600, RefreshToken), SyncJsonContext.Default.TokenResponseDto);
        }

        if (!Linked || request.Headers.Authorization?.Parameter != AccessToken)
        {
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        }

        if (Failure is { } failure)
        {
            return new HttpResponseMessage(failure);
        }

        var api = path["/api/v1/".Length..];
        var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
        switch (request.Method.Method, api)
        {
            case ("GET", "link"):
                return Json(HttpStatusCode.OK, new LinkInfoDto("St. Example", "Olivia", "Beamer PC", DateTimeOffset.UtcNow), SyncJsonContext.Default.LinkInfoDto);
            case ("DELETE", "link"):
                Linked = false;
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            case ("POST", "sync/songs"):
                return Json(HttpStatusCode.OK, new SongSyncResponse(1, [], [], false), SyncJsonContext.Default.SongSyncResponse);
            case ("POST", "sync/usage"):
                return Json(HttpStatusCode.OK, new UsageSyncResponse(1, [], false), SyncJsonContext.Default.UsageSyncResponse);
            case ("GET", "library/bible" or "library/media"):
                return Json(HttpStatusCode.OK, new List<LibraryFileDto>(), SyncJsonContext.Default.ListLibraryFileDto);
            case ("GET", "schedules"):
                var from = DateOnly.Parse(query["from"]!, System.Globalization.CultureInfo.InvariantCulture);
                var to = DateOnly.Parse(query["to"]!, System.Globalization.CultureInfo.InvariantCulture);
                var drafts = query["drafts"] == "true";
                return Json(HttpStatusCode.OK, Schedules.Where(s => s.Date >= from && s.Date <= to && (drafts || s.Status == ScheduleStatus.Final)).ToList(), SyncJsonContext.Default.ListScheduleSummaryDto);
            case ("GET", _) when api.StartsWith("schedules/", StringComparison.Ordinal) && api.EndsWith("/package", StringComparison.Ordinal):
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Package) };
            case ("POST", "schedules"):
                var bytes = await request.Content!.ReadAsByteArrayAsync(cancellationToken);
                var date = DateOnly.Parse(query["date"]!, System.Globalization.CultureInfo.InvariantCulture);
                Uploads.Add((date, query["title"]!, bytes.Length));
                return Json(HttpStatusCode.OK, new ScheduleSummaryDto(Guid.NewGuid(), date, query["title"]!, ScheduleStatus.Draft, DateTimeOffset.UtcNow, 1), SyncJsonContext.Default.ScheduleSummaryDto);
            case ("PUT", _) when api.StartsWith("schedules/", StringComparison.Ordinal) && api.EndsWith("/package", StringComparison.Ordinal):
                var id = Guid.Parse(api["schedules/".Length..^"/package".Length]);
                var version = int.Parse(query["version"]!, System.Globalization.CultureInfo.InvariantCulture);
                var index = Schedules.FindIndex(s => s.Id == id);
                if (index < 0)
                {
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                }

                if (Schedules[index].Version != version)
                {
                    return new HttpResponseMessage(HttpStatusCode.Conflict) { Content = new StringContent("\"Someone changed this schedule on the portal after you opened it.\"") };
                }

                if (Schedules[index].Status == ScheduleStatus.Final && query["reopen"] != "true")
                {
                    return new HttpResponseMessage((HttpStatusCode)423) { Content = new StringContent("This schedule is ready on the portal. Put it back to draft there first.") };
                }

                var content = await request.Content!.ReadAsByteArrayAsync(cancellationToken);
                Replacements.Add((id, version, content.Length));
                Schedules[index] = Schedules[index] with { Version = version + 1, Modified = DateTimeOffset.UtcNow, Status = ScheduleStatus.Draft };
                return Json(HttpStatusCode.OK, Schedules[index], SyncJsonContext.Default.ScheduleSummaryDto);
            default:
                return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    /// <summary>Plays the browser: approves (or denies) on the "consent page" by calling the app's loopback address.</summary>
    public static async Task ApproveAsync(Uri authorize, bool allow = true)
    {
        var query = System.Web.HttpUtility.ParseQueryString(authorize.Query);
        var redirect = query["redirect_uri"]!;
        var answer = allow ? "code=good-code" : "error=access_denied";
        using var browser = new HttpClient();
        using var response = await browser.GetAsync(new Uri($"{redirect}?{answer}&state={Uri.EscapeDataString(query["state"]!)}"));
        response.EnsureSuccessStatusCode();
    }

    private static HttpResponseMessage Json<T>(HttpStatusCode status, T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) =>
        new(status) { Content = JsonContent.Create(value, type) };
}
