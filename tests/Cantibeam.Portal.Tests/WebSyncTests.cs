using System.Net;
using System.Net.Http.Json;
using Cantibeam.Core.Schedules;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services.Planning;
using Cantibeam.Portal.Services.Security;
using Cantibeam.Sync.Contracts;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace Cantibeam.Portal.Tests;

public sealed class WebSyncTests
{
    private const string Redirect = "http://127.0.0.1:5000/callback";
    private static readonly string Verifier = new('v', 50);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string AuthorizePath(string? redirect = Redirect) =>
        $"/oauth/authorize?client_id={SyncApi.DesktopClientId}&redirect_uri={Uri.EscapeDataString(redirect ?? string.Empty)}&response_type=code" +
        $"&code_challenge={Secrets.PkceChallenge(Verifier)}&code_challenge_method=S256&state=xyz&device_name=Beamer";

    /// <summary>Links an app through the consent page and the token endpoint, as the desktop app does.</summary>
    private static async Task<TokenResponseDto> LinkAsync(WebFixture web)
    {
        string location;
        using (var consent = await web.PostFormAsync(AuthorizePath(), "consent", new Dictionary<string, string> { ["Decision"] = "allow", ["Device"] = "Beamer PC" }))
        {
            Assert.Equal(HttpStatusCode.Redirect, consent.StatusCode);
            location = consent.Headers.Location!.OriginalString;
        }

        Assert.StartsWith(Redirect + "?code=", location, StringComparison.Ordinal);
        Assert.EndsWith("&state=xyz", location, StringComparison.Ordinal);
        var code = Uri.UnescapeDataString(location.Split("code=")[1].Split('&')[0]);

        using var token = await web.Client.PostAsync(new Uri("/oauth/token", UriKind.Relative), new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["code_verifier"] = Verifier,
            ["redirect_uri"] = Redirect,
            ["client_id"] = SyncApi.DesktopClientId,
        }), Ct);
        Assert.Equal(HttpStatusCode.OK, token.StatusCode);
        Assert.Equal("no-store", token.Headers.CacheControl!.ToString());
        return (await token.Content.ReadFromJsonAsync(SyncJsonContext.Default.TokenResponseDto, Ct))!;
    }

    private static HttpRequestMessage Api(HttpMethod method, string path, string token, HttpContent? content = null)
    {
        var request = new HttpRequestMessage(method, new Uri("/api/v1/" + path, UriKind.Relative)) { Content = content };
        request.Headers.Authorization = WebFixture.Bearer(token);
        return request;
    }

    [Fact]
    public async Task The_consent_page_checks_the_request_and_can_be_declined()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        var page = (await web.GetAsync(AuthorizePath())).Html;
        Assert.Contains("asks to connect to St. Example", page, StringComparison.Ordinal);
        Assert.Contains("value=\"Beamer\"", page, StringComparison.Ordinal);
        Assert.Contains("This link request is not valid", (await web.GetAsync(AuthorizePath("https://evil.example/"))).Html, StringComparison.Ordinal);

        using var declined = await web.PostFormAsync(AuthorizePath(), "consent", new Dictionary<string, string> { ["Decision"] = "deny" });
        Assert.Equal(Redirect + "?error=access_denied&state=xyz", declined.Headers.Location!.OriginalString);

        // Not signed in: to the sign-in page first, coming back afterwards.
        var (status, _) = await web.GetAsync(AuthorizePath(), web.NewBrowser());
        Assert.Equal(HttpStatusCode.Redirect, status);
    }

    [Fact]
    public async Task The_token_endpoint_answers_in_oauth_terms()
    {
        await using var web = await WebFixture.CreateAsync();
        using var json = await web.Client.PostAsJsonAsync(new Uri("/oauth/token", UriKind.Relative), new { grant_type = "refresh_token" }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, json.StatusCode);
        Assert.Equal("invalid_request", (await json.Content.ReadFromJsonAsync(SyncJsonContext.Default.TokenErrorDto, Ct))!.Error);

        using var grant = await web.Client.PostAsync(new Uri("/oauth/token", UriKind.Relative), new FormUrlEncodedContent(new Dictionary<string, string> { ["grant_type"] = "password" }), Ct);
        Assert.Equal("unsupported_grant_type", (await grant.Content.ReadFromJsonAsync(SyncJsonContext.Default.TokenErrorDto, Ct))!.Error);

        using var client = await web.Client.PostAsync(new Uri("/oauth/token", UriKind.Relative), new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = "x",
            ["client_id"] = "someone-else",
        }), Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, client.StatusCode);
    }

    [Fact]
    public async Task A_linked_app_syncs_through_the_api()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        var tokens = await LinkAsync(web);
        var token = tokens.AccessToken;

        using (var anonymous = await web.Client.GetAsync(new Uri("/api/v1/link", UriKind.Relative), Ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
            Assert.Contains("invalid_token", anonymous.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
        }

        using (var link = await web.Client.SendAsync(Api(HttpMethod.Get, "link", token), Ct))
        {
            var info = (await link.Content.ReadFromJsonAsync(SyncJsonContext.Default.LinkInfoDto, Ct))!;
            Assert.Equal(("St. Example", "Beamer PC"), (info.OrganisationName, info.DeviceName));
        }

        // Songs.
        var song = new SongDto { SyncId = Guid.NewGuid(), Title = "Be Thou My Vision", Lyrics = "Be thou my vision", Modified = DateTimeOffset.UtcNow };
        using (var songs = await web.Client.SendAsync(Api(HttpMethod.Post, "sync/songs", token, JsonContent.Create(new SongSyncRequest(0, [song], []), SyncJsonContext.Default.SongSyncRequest)), Ct))
        {
            Assert.Equal(HttpStatusCode.OK, songs.StatusCode);
            Assert.True((await songs.Content.ReadFromJsonAsync(SyncJsonContext.Default.SongSyncResponse, Ct))!.Cursor > 0);
        }

        using (var empty = await web.Client.SendAsync(Api(HttpMethod.Post, "sync/songs", token, new StringContent("null", System.Text.Encoding.UTF8, "application/json")), Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        }

        // Usage.
        var use = new SongUseDto(Guid.NewGuid(), song.SyncId, song.Title, string.Empty, "30639", string.Empty, DateTimeOffset.UtcNow);
        using (var usage = await web.Client.SendAsync(Api(HttpMethod.Post, "sync/usage", token, JsonContent.Create(new UsageSyncRequest(0, [use]), SyncJsonContext.Default.UsageSyncRequest)), Ct))
        {
            Assert.Equal(HttpStatusCode.OK, usage.StatusCode);
        }

        using (var noUsage = await web.Client.SendAsync(Api(HttpMethod.Post, "sync/usage", token, new StringContent("null", System.Text.Encoding.UTF8, "application/json")), Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, noUsage.StatusCode);
        }

        // Library files.
        using (var put = Api(HttpMethod.Put, "library/media/images/cross.png", token, new ByteArrayContent([1, 2, 3])))
        {
            put.Headers.Add("X-Modified", "2026-12-01T10:00:00Z");
            using var stored = await web.Client.SendAsync(put, Ct);
            Assert.Equal(HttpStatusCode.OK, stored.StatusCode);
        }

        using (var list = await web.Client.SendAsync(Api(HttpMethod.Get, "library/media", token), Ct))
        {
            var files = (await list.Content.ReadFromJsonAsync(SyncJsonContext.Default.ListLibraryFileDto, Ct))!;
            Assert.Equal("images/cross.png", Assert.Single(files).Name);
        }

        using (var get = await web.Client.SendAsync(Api(HttpMethod.Get, "library/media/images/cross.png", token), Ct))
        {
            Assert.Equal([1, 2, 3], await get.Content.ReadAsByteArrayAsync(Ct));
            Assert.True(get.Headers.Contains("X-Content-Sha256"));
        }

        Assert.Equal(HttpStatusCode.NotFound, (await web.Client.SendAsync(Api(HttpMethod.Get, "library/audio", token), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await web.Client.SendAsync(Api(HttpMethod.Get, "library/audio/x.mp3", token), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await web.Client.SendAsync(Api(HttpMethod.Put, "library/audio/x.mp3", token, new ByteArrayContent([1])), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await web.Client.SendAsync(Api(HttpMethod.Put, "library/media/other/x.png", token, new ByteArrayContent([1])), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await web.Client.SendAsync(Api(HttpMethod.Delete, "library/media/images/cross.png", token), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await web.Client.SendAsync(Api(HttpMethod.Delete, "library/media/images/cross.png", token), Ct)).StatusCode);

        // Schedules: upload one, list it with drafts, download it.
        var schedule = new Schedule();
        schedule.Items.Add(new TextItem("Welcome", "Good morning"));
        var file = Path.Combine(web.DataDirectory, "upload" + ScheduleFile.Extension);
        await ScheduleFile.SaveAsync(schedule, file, embedMedia: true, Ct);
        Guid id;
        using (var upload = await web.Client.SendAsync(Api(HttpMethod.Post, "schedules?date=2026-12-13&title=Advent", token, new ByteArrayContent(await File.ReadAllBytesAsync(file, Ct))), Ct))
        {
            Assert.Equal(HttpStatusCode.Created, upload.StatusCode);
            id = (await upload.Content.ReadFromJsonAsync(SyncJsonContext.Default.ScheduleSummaryDto, Ct))!.Id;
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await web.Client.SendAsync(Api(HttpMethod.Post, "schedules?date=13-12-2026&title=x", token, new ByteArrayContent([1])), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await web.Client.SendAsync(Api(HttpMethod.Post, "schedules?date=2026-12-13&title=x", token, new ByteArrayContent([1])), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await web.Client.SendAsync(Api(HttpMethod.Get, "schedules?from=x&to=2026-12-31", token), Ct)).StatusCode);

        using (var finals = await web.Client.SendAsync(Api(HttpMethod.Get, "schedules?from=2026-12-01&to=2026-12-31", token), Ct))
        {
            Assert.Empty((await finals.Content.ReadFromJsonAsync(SyncJsonContext.Default.ListScheduleSummaryDto, Ct))!);
        }

        using (var all = await web.Client.SendAsync(Api(HttpMethod.Get, "schedules?from=2026-12-01&to=2026-12-31&drafts=true", token), Ct))
        {
            Assert.Equal("Advent", Assert.Single((await all.Content.ReadFromJsonAsync(SyncJsonContext.Default.ListScheduleSummaryDto, Ct))!).Title);
        }

        // A draft only when the user picks it in the app (automatic downloads list final schedules only).
        Assert.Equal(HttpStatusCode.OK, (await web.Client.SendAsync(Api(HttpMethod.Get, $"schedules/{id}/package", token), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await web.Client.SendAsync(Api(HttpMethod.Get, $"schedules/{Guid.NewGuid()}/package", token), Ct)).StatusCode);
        await using (var scope = web.Services.CreateAsyncScope())
        {
            var owner = await scope.ServiceProvider.GetRequiredService<UserManager<PortalUser>>().FindByEmailAsync("olivia@example.org");
            await scope.ServiceProvider.GetRequiredService<ScheduleService>().SetStatusAsync(owner!.Id, id, ScheduleStatus.Final, Ct);
        }

        using (var package = await web.Client.SendAsync(Api(HttpMethod.Get, $"schedules/{id}/package", token), Ct))
        {
            Assert.Equal(HttpStatusCode.OK, package.StatusCode);
            Assert.Equal("application/zip", package.Content.Headers.ContentType!.MediaType);
        }

        // The signed-in member downloads the same, plus the usage report.
        Assert.Equal(HttpStatusCode.OK, (await web.Client.GetAsync(new Uri($"/download/schedule/{id}", UriKind.Relative), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await web.Client.GetAsync(new Uri($"/download/schedule/{Guid.NewGuid()}", UriKind.Relative), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await web.Client.GetAsync(new Uri($"/download/schedule/{id}/file/{Guid.NewGuid()}", UriKind.Relative), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await web.Client.GetAsync(new Uri("/download/library/media/images/none.png", UriKind.Relative), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await web.Client.GetAsync(new Uri("/download/library/audio/none.png", UriKind.Relative), Ct)).StatusCode);
        var today = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        using (var csv = await web.Client.GetAsync(new Uri($"/download/usage?from={today}&to={today}", UriKind.Relative), Ct))
        {
            Assert.Contains("30639", await csv.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await web.Client.GetAsync(new Uri("/download/usage?from=2026-12-31&to=2026-01-01", UriKind.Relative), Ct)).StatusCode);

        // The app unlinks itself; its token stops working.
        Assert.Equal(HttpStatusCode.NoContent, (await web.Client.SendAsync(Api(HttpMethod.Delete, "link", token), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await web.Client.SendAsync(Api(HttpMethod.Get, "link", token), Ct)).StatusCode);
    }

    [Fact]
    public async Task Members_only_download_what_is_theirs()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        var stranger = web.NewBrowser();
        await web.RegisterAsync("someone@example.org", stranger);
        Guid id;
        await using (var scope = web.Services.CreateAsyncScope())
        {
            var owner = await scope.ServiceProvider.GetRequiredService<UserManager<PortalUser>>().FindByEmailAsync("olivia@example.org");
            id = await scope.ServiceProvider.GetRequiredService<ScheduleService>().CreateAsync(owner!.Id, new DateOnly(2026, 12, 13), "Ours", cancellationToken: Ct);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync(new Uri($"/download/schedule/{id}", UriKind.Relative), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await web.Client.GetAsync(new Uri($"/download/schedule/{id}", UriKind.Relative), Ct)).StatusCode);
    }

    [Theory]
    [InlineData("/", "Coming schedules")]
    [InlineData("/schedules", "New schedule")]
    [InlineData("/songs", "New song")]
    [InlineData("/songs/new", "Reformat")]
    [InlineData("/library", "Bibles")]
    [InlineData("/statistics", "Download as CSV")]
    [InlineData("/notes", "New note")]
    [InlineData("/organisation", "Invite someone by e-mail")]
    [InlineData("/account/profile", "The organisation&#x27;s language")]
    public async Task Every_page_renders_for_a_member(string path, string text)
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        var (status, html) = await web.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(text, html, StringComparison.Ordinal);
        Assert.Contains("<h1", html, StringComparison.Ordinal);
    }
}
