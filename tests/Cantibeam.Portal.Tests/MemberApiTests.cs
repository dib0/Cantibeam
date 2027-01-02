using System.Net;
using Cantibeam.Core.Songs;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Library;
using Cantibeam.Portal.Services.Organisations;
using Cantibeam.Portal.Services.Planning;
using Cantibeam.Portal.Services.Security;
using Cantibeam.Portal.Services.Sync;
using Cantibeam.Sync.Client;
using Cantibeam.Sync.Contracts;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Cantibeam.Portal.Tests;

/// <summary>One simulated phone with the Cantibeam mobile app: its own tokens and its client of the member API.</summary>
internal sealed class FakePhone : IDisposable
{
    public static readonly Uri PortalAddress = new("http://localhost/");

    public FakePhone(WebFixture web)
    {
        Http = new HttpClient(web.Services.GetRequiredService<IServer>() is TestServer server ? server.CreateHandler() : throw new InvalidOperationException());
        Portal = MemberClient.ForMobile(Http, PortalAddress, Tokens);
        Client = new MemberClient(Portal);
    }

    public HttpClient Http { get; }

    public MemoryTokens Tokens { get; } = new();

    public PortalClient Portal { get; }

    public MemberClient Client { get; }

    /// <summary>A phone linked for a member, without a browser: the code is made as the consent page makes it.</summary>
    public static async Task<FakePhone> LinkedAsync(WebFixture web, Guid userId, string device = "Phone")
    {
        var ct = TestContext.Current.CancellationToken;
        var phone = new FakePhone(web);
        var verifier = new string('p', 50);
        await using var scope = web.Services.CreateAsyncScope();
        var links = scope.ServiceProvider.GetRequiredService<AppLinkService>();
        var code = await links.CreateCodeAsync(userId, device, MemberApi.MobileRedirect, Secrets.PkceChallenge(verifier), MemberApi.MobileClientId, ct);
        await phone.Client.AcceptTokensAsync(await links.ExchangeCodeAsync(code, verifier, MemberApi.MobileRedirect, MemberApi.MobileClientId, ct), ct);
        return phone;
    }

    public void Dispose()
    {
        Portal.Dispose();
        Http.Dispose();
    }
}

/// <summary>The member API over HTTP, as the mobile app uses it: linking a phone, and everything a member does with it.</summary>
public sealed class MemberApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<PortalUser> OwnerAsync(WebFixture web)
    {
        await using var scope = web.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<PortalUser>>().FindByEmailAsync("olivia@example.org"))!;
    }

    private static async Task<T> WithAsync<TService, T>(WebFixture web, Func<TService, Task<T>> work)
        where TService : notnull
    {
        await using var scope = web.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<TService>());
    }

    private static async Task WithAsync<TService>(WebFixture web, Func<TService, Task> work)
        where TService : notnull
    {
        await using var scope = web.Services.CreateAsyncScope();
        await work(scope.ServiceProvider.GetRequiredService<TService>());
    }

    private static async Task<PortalUser> AddMemberAsync(WebFixture web, PortalUser owner)
    {
        await WithAsync<MemberService>(web, m => m.InviteAsync(owner.Id, "mark@example.org", token => new Uri("https://portal.test/invite/" + token), Ct));
        var (user, errors) = await WithAsync<MemberService, (PortalUser?, IReadOnlyList<string>)>(web,
            async m => await m.AcceptInvitationAsync(web.Mail.LastToken(), "Mark Member", "another good password", Ct));
        Assert.Empty(errors);
        return user!;
    }

    [Fact]
    public async Task A_phone_is_linked_through_the_consent_page_and_unlinks_itself()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        using var phone = new FakePhone(web);
        var attempt = MobileLinker.Begin(FakePhone.PortalAddress, "Olivia's phone");

        var (status, page) = await web.GetAsync(attempt.Authorize.PathAndQuery);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("on your phone", page, StringComparison.Ordinal);
        Assert.Contains("Olivia&#x27;s phone", page, StringComparison.Ordinal);

        using var consent = await web.PostFormAsync(attempt.Authorize.PathAndQuery, "consent", new Dictionary<string, string> { ["Decision"] = "allow", ["Device"] = "Olivia's phone" });
        var callback = consent.Headers.Location!;
        Assert.Equal(("cantibeam", "link"), (callback.Scheme, callback.Host));
        await phone.Client.AcceptTokensAsync(await MobileLinker.CompleteAsync(phone.Http, attempt, MobileLinker.AnswerOf(callback), Ct), Ct);

        var overview = await phone.Client.OverviewAsync(Ct);
        Assert.Equal(("Olivia Owner", "St. Example", true, "en"), (overview.Profile.UserName, overview.Profile.OrganisationName, overview.Profile.IsOwner, overview.Profile.Language));
        var owner = await OwnerAsync(web);
        var link = Assert.Single(await WithAsync<AppLinkService, IReadOnlyList<AppLinkView>>(web, l => l.ListAsync(owner.Id, Ct)));
        Assert.Equal((AppLinkKind.Mobile, "Olivia's phone"), (link.Kind, link.DeviceName));
        Assert.Contains("Mobile app", (await web.GetAsync("/organisation")).Html, StringComparison.Ordinal);

        // The code was used: a second exchange is refused.
        await Assert.ThrowsAsync<PortalClientException>(() => MobileLinker.CompleteAsync(phone.Http, attempt, MobileLinker.AnswerOf(callback), Ct));

        await phone.Client.UnlinkAsync(Ct);
        Assert.False(phone.Client.IsLinked);
        Assert.Empty(await WithAsync<AppLinkService, IReadOnlyList<AppLinkView>>(web, l => l.ListAsync(owner.Id, Ct)));
        Assert.Equal(PortalFailure.Unlinked, (await Assert.ThrowsAsync<PortalClientException>(() => phone.Client.OverviewAsync(Ct))).Failure);
    }

    [Fact]
    public async Task Linking_is_refused_when_the_member_declines_or_the_answer_is_not_ours()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        using var phone = new FakePhone(web);
        var attempt = MobileLinker.Begin(FakePhone.PortalAddress, null);
        Assert.Contains("device_name=Cantibeam", attempt.Authorize.Query, StringComparison.Ordinal);

        using var denied = await web.PostFormAsync(attempt.Authorize.PathAndQuery, "consent", new Dictionary<string, string> { ["Decision"] = "deny" });
        var cancelled = await Assert.ThrowsAsync<PortalClientException>(() => MobileLinker.CompleteAsync(phone.Http, attempt, MobileLinker.AnswerOf(denied.Headers.Location!), Ct));
        Assert.Equal("Linking was cancelled in the browser.", cancelled.Message);

        var state = new Dictionary<string, string> { ["state"] = attempt.State };
        Assert.Contains("does not belong", (await Assert.ThrowsAsync<PortalClientException>(() =>
            MobileLinker.CompleteAsync(phone.Http, attempt, new Dictionary<string, string> { ["state"] = "other", ["code"] = "x" }, Ct))).Message, StringComparison.Ordinal);
        Assert.Contains("does not belong", (await Assert.ThrowsAsync<PortalClientException>(() =>
            MobileLinker.CompleteAsync(phone.Http, attempt, new Dictionary<string, string>(), Ct))).Message, StringComparison.Ordinal);
        Assert.Equal("The portal sent no code.", (await Assert.ThrowsAsync<PortalClientException>(() => MobileLinker.CompleteAsync(phone.Http, attempt, state, Ct))).Message);
        Assert.Equal("The portal refused to link: server_error", (await Assert.ThrowsAsync<PortalClientException>(() =>
            MobileLinker.CompleteAsync(phone.Http, attempt, new Dictionary<string, string>(state) { ["error"] = "server_error" }, Ct))).Message);
        Assert.Contains("refused to link (400)", (await Assert.ThrowsAsync<PortalClientException>(() =>
            MobileLinker.CompleteAsync(phone.Http, attempt, new Dictionary<string, string>(state) { ["code"] = "not-a-code" }, Ct))).Message, StringComparison.Ordinal);

        // The mobile client's code only ever goes to the app's own address.
        var elsewhere = attempt.Authorize.PathAndQuery.Replace(Uri.EscapeDataString(MemberApi.MobileRedirect), Uri.EscapeDataString("https://evil.example/cb"), StringComparison.Ordinal);
        Assert.Contains("This link request is not valid", (await web.GetAsync(elsewhere)).Html, StringComparison.Ordinal);
    }

    [Fact]
    public void The_browser_answer_is_read_from_the_app_address()
    {
        var answer = MobileLinker.AnswerOf(new Uri("cantibeam://link?code=a%2Bb&state=s+1&flag"));
        Assert.Equal(("a+b", "s 1", string.Empty), (answer["code"], answer["state"], answer["flag"]));
        Assert.Empty(MobileLinker.AnswerOf(new Uri("cantibeam://link")));
    }

    [Theory]
    [InlineData("/oauth/authorize", "cantibeam://link", " cantibeam:")]
    [InlineData("/oauth/authorize", "cantibeam://elsewhere", "")]
    [InlineData("/privacy", "cantibeam://link", "")]
    public void The_consent_page_may_answer_to_the_mobile_app_only(string path, string redirect, string expected)
    {
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        context.Request.Path = path;
        context.Request.QueryString = Microsoft.AspNetCore.Http.QueryString.Create("redirect_uri", redirect);
        Assert.Equal(expected, Infrastructure.SecurityHeaders.ConsentRedirectOrigin(context.Request));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("  ", null)]
    [InlineData("<html>oops</html>", null)]
    [InlineData("\"Plain reason\"", "Plain reason")]
    [InlineData("{\"message\":\"Told in JSON\"}", "Told in JSON")]
    [InlineData("{\"message\":\"\"}", null)]
    [InlineData("{not json", null)]
    public void A_refusal_gives_its_reason_when_it_has_one(string? detail, string? expected) => Assert.Equal(expected, PortalClient.Reason(detail));

    [Fact]
    public async Task Each_kind_of_token_works_on_its_own_api_only()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        var owner = await OwnerAsync(web);
        using var phone = await FakePhone.LinkedAsync(web, owner.Id);
        await phone.Client.OverviewAsync(Ct);

        // The phone's own token, as it was last refreshed: fine on the member API, refused for syncing and for the MCP server.
        using var browser = new HttpClient(web.Services.GetRequiredService<IServer>() is TestServer server ? server.CreateHandler() : throw new InvalidOperationException()) { BaseAddress = FakePhone.PortalAddress };
        using var refreshed = await browser.PostAsync(new Uri("/oauth/token", UriKind.Relative), new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["refresh_token"] = phone.Tokens.RefreshToken!, ["client_id"] = MemberApi.MobileClientId,
        }), Ct);
        var mobile = (await System.Net.Http.Json.HttpContentJsonExtensions.ReadFromJsonAsync(refreshed.Content, SyncJsonContext.Default.TokenResponseDto, Ct))!;
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(browser, "/api/v1/member/overview", mobile.AccessToken));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(browser, "/api/v1/link", mobile.AccessToken));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(browser, "/api/v1/schedules", mobile.AccessToken));

        // A mobile refresh token is not refreshed for another client.
        using var wrongClient = await browser.PostAsync(new Uri("/oauth/token", UriKind.Relative), new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["refresh_token"] = mobile.RefreshToken, ["client_id"] = SyncApi.DesktopClientId,
        }), Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongClient.StatusCode);

        // A desktop app's token, and no token at all.
        var desktop = await WithAsync<AppLinkService, TokenResponseDto>(web, async links =>
        {
            var verifier = new string('d', 50);
            var code = await links.CreateCodeAsync(owner.Id, "Church PC", "http://127.0.0.1:5000/callback", Secrets.PkceChallenge(verifier), Ct);
            return await links.ExchangeCodeAsync(code, verifier, "http://127.0.0.1:5000/callback", SyncApi.DesktopClientId, Ct);
        });
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(browser, "/api/v1/link", desktop.AccessToken));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(browser, "/api/v1/member/overview", desktop.AccessToken));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(browser, "/api/v1/member/overview", null));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(browser, "/api/v1/member/overview", "made-up"));
    }

    [Fact]
    public async Task A_chat_bridge_is_linked_with_a_code_from_the_consent_page_and_reaches_the_chats_only()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        var owner = await OwnerAsync(web);
        var mark = await AddMemberAsync(web, owner);
        Assert.False(mark.MayLinkApps);
        var verifier = new string('b', 50);
        var authorize = $"/oauth/authorize?client_id={MemberApi.BridgeClientId}&redirect_uri={Uri.EscapeDataString(MemberApi.BridgeRedirect)}&response_type=code" +
            $"&code_challenge={Secrets.PkceChallenge(verifier)}&code_challenge_method=S256&device_name=Matrix";

        var (status, page) = await web.GetAsync(authorize);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("A chat bridge asks to use the chat of St. Example as you.", page, StringComparison.Ordinal);

        // Saying no leaves nothing behind, and there is no address to send the answer to.
        using var denied = await web.PostFormAsync(authorize, "consent", new Dictionary<string, string> { ["Decision"] = "deny" });
        Assert.Equal(HttpStatusCode.OK, denied.StatusCode);
        Assert.Contains("Nothing was linked", await denied.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        // Saying yes shows the code, for the member to hand to the bridge.
        using var consent = await web.PostFormAsync(authorize, "consent", new Dictionary<string, string> { ["Decision"] = "allow", ["Device"] = "My Matrix" });
        Assert.Equal(HttpStatusCode.OK, consent.StatusCode);
        var shown = System.Text.RegularExpressions.Regex.Match(await consent.Content.ReadAsStringAsync(Ct), "id=\"bridge-code\"[^>]*>([^<]+)<");
        Assert.True(shown.Success);

        using var browser = new HttpClient(web.Services.GetRequiredService<IServer>() is TestServer server ? server.CreateHandler() : throw new InvalidOperationException()) { BaseAddress = FakePhone.PortalAddress };
        using var exchanged = await browser.PostAsync(new Uri("/oauth/token", UriKind.Relative), new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["code"] = shown.Groups[1].Value.Trim(), ["code_verifier"] = verifier,
            ["redirect_uri"] = MemberApi.BridgeRedirect, ["client_id"] = MemberApi.BridgeClientId,
        }), Ct);
        Assert.Equal(HttpStatusCode.OK, exchanged.StatusCode);
        var bridge = (await System.Net.Http.Json.HttpContentJsonExtensions.ReadFromJsonAsync(exchanged.Content, SyncJsonContext.Default.TokenResponseDto, Ct))!;
        var link = Assert.Single(await WithAsync<AppLinkService, IReadOnlyList<AppLinkView>>(web, l => l.ListAsync(owner.Id, Ct)));
        Assert.Equal((AppLinkKind.Bridge, "My Matrix"), (link.Kind, link.DeviceName));
        Assert.Contains("Chat bridge", (await web.GetAsync("/organisation")).Html, StringComparison.Ordinal);

        // The chats, and nothing else a member can do.
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(browser, "/api/v1/member/chat/me", bridge.AccessToken));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(browser, "/api/v1/member/chat/conversations", bridge.AccessToken));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(browser, "/api/v1/member/overview", bridge.AccessToken));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(browser, "/api/v1/member/schedules", bridge.AccessToken));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(browser, "/api/v1/link", bridge.AccessToken));

        // Its refresh token is its own client's, and a bridge's code only ever goes to the page.
        using var wrongClient = await browser.PostAsync(new Uri("/oauth/token", UriKind.Relative), new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["refresh_token"] = bridge.RefreshToken, ["client_id"] = MemberApi.MobileClientId,
        }), Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongClient.StatusCode);
        var elsewhere = authorize.Replace(Uri.EscapeDataString(MemberApi.BridgeRedirect), Uri.EscapeDataString("https://evil.example/cb"), StringComparison.Ordinal);
        Assert.Contains("This link request is not valid", (await web.GetAsync(elsewhere)).Html, StringComparison.Ordinal);

        // Every member may link a bridge to their own chats, and the bridge unlinks itself.
        var marks = await WithAsync<AppLinkService, TokenResponseDto>(web, async links =>
        {
            var code = await links.CreateCodeAsync(mark.Id, "Mark's Matrix", MemberApi.BridgeRedirect, Secrets.PkceChallenge(verifier), MemberApi.BridgeClientId, Ct);
            return await links.ExchangeCodeAsync(code, verifier, MemberApi.BridgeRedirect, MemberApi.BridgeClientId, Ct);
        });
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(browser, "/api/v1/member/chat/me", marks.AccessToken));
        using var unlink = new HttpRequestMessage(HttpMethod.Delete, new Uri("/api/v1/member/link", UriKind.Relative));
        unlink.Headers.Authorization = WebFixture.Bearer(marks.AccessToken);
        using var unlinked = await browser.SendAsync(unlink, Ct);
        Assert.Equal(HttpStatusCode.NoContent, unlinked.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(browser, "/api/v1/member/chat/me", marks.AccessToken));
    }

    [Theory]
    [InlineData("GET", "/api/v1/member/chat/conversations", true)]
    [InlineData("POST", "/API/v1/member/chat/conversations/1/messages", true)]
    [InlineData("DELETE", "/api/v1/member/link", true)]
    [InlineData("GET", "/api/v1/member/link", false)]
    [InlineData("GET", "/api/v1/member/chatter", false)]
    [InlineData("GET", "/api/v1/member/schedules", false)]
    [InlineData("DELETE", "/api/v1/member/schedules/1", false)]
    public void A_chat_bridge_reaches_the_chat_calls_and_its_own_link(string method, string path, bool expected)
    {
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;
        Assert.Equal(expected, Api.MemberApiEndpoints.IsForBridge(context.Request));
    }

    private static async Task<HttpStatusCode> StatusAsync(HttpClient client, string path, string? token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
        if (token is not null)
        {
            request.Headers.Authorization = WebFixture.Bearer(token);
        }

        using var response = await client.SendAsync(request, Ct);
        return response.StatusCode;
    }

    [Fact]
    public async Task A_member_plans_a_service_from_the_phone()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        var owner = await OwnerAsync(web);
        var mark = await AddMemberAsync(web, owner);
        Assert.False(mark.MayLinkApps);
        var grace = await WithAsync<SongLibraryService, Guid>(web, s => s.SaveAsync(owner.Id, new Song
        {
            Title = "Amazing Grace", Author = "John Newton", Ccli = "22025", SongBook = "Hymns", SongNumber = "12", Key = "G",
            Lyrics = "Verse 1\nG       C\nAmazing grace, how sweet the sound\nthat saved a wretch like me\n\nVerse 2\nTwas grace that taught my heart to fear",
            Translations = new Dictionary<string, string>(StringComparer.Ordinal) { ["Nederlands"] = "Genade, zo oneindig groot" },
        }, Ct));
        await WithAsync<LibraryService>(web, l => l.UploadAsync(owner.Id, LibraryFileKind.Bible, "Test.xml", new MemoryStream(System.Text.Encoding.UTF8.GetBytes(TestBibles.Xml)), Ct));

        // Every member may use the app, also one who may not link a church computer.
        using var phone = await FakePhone.LinkedAsync(web, mark.Id, "Mark's phone");
        var client = phone.Client;
        var choices = await client.ChoicesAsync(Ct);
        Assert.Equal(["Test.xml"], choices.Bibles);
        Assert.Equal(["Mark Member", "Olivia Owner"], choices.People.Select(p => p.Name));
        Assert.Empty(choices.Templates);

        var day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(3);
        var created = await client.CreateScheduleAsync(new NewScheduleRequest(day, "Morning service"), Ct);
        Assert.Equal((day, "Morning service", ScheduleStatus.Draft, 0), (created.Date, created.Title, created.Status, created.Items.Count));
        var id = created.Id;

        // Songs are found by book and number, and show when they were last sung.
        var found = Assert.Single(await client.SongsAsync("hymns 12", Ct));
        Assert.Equal((grace, "Amazing Grace", "Hymns 12", null), (found.Id, found.Title, found.Reference, found.LastUsed));
        Assert.Single(await client.SongsAsync(null, Ct));
        var song = await client.SongAsync(grace, Ct);
        Assert.Equal(("G", "22025", 2), (song.Key, song.Ccli, song.Sections.Count));
        Assert.Equal(["Nederlands"], song.Translations);
        Assert.Equal("G       C", song.Sections[0].Chords[0]);
        Assert.Equal(string.Empty, song.Sections[0].Chords[1]);

        await client.AddItemAsync(id, new NewItemRequest("song", SongId: grace, Verses: "1"), Ct);
        await client.AddItemAsync(id, new NewItemRequest("bible", Reference: "John 3:16-17"), Ct);
        await client.AddItemAsync(id, new NewItemRequest("text", Title: "Welcome", Text: "Welcome everyone"), Ct);
        await client.AddItemAsync(id, new NewItemRequest("countdown", Minutes: 5), Ct);
        var filled = await client.AddItemAsync(id, new NewItemRequest("overview", Position: 1), Ct);
        Assert.Equal(["overview", "song", "bible", "text", "countdown"], filled.Items.Select(i => i.Kind));
        Assert.Equal([1, 2, 3, 4, 5], filled.Items.Select(i => i.Position));
        var sung = filled.Items[1];
        Assert.Equal(("Amazing Grace: 1", "John Newton", grace, "G"), (sung.Title, sung.Detail, sung.SongId, sung.Key));
        Assert.Equal("Verse 1", Assert.Single(sung.Sections).Title);
        Assert.Equal(("Test Bible", "16 For God so loved the world 17 For God sent not his Son"), (filled.Items[2].Detail, filled.Items[2].Text));
        Assert.Equal("Welcome everyone", filled.Items[3].Text);

        // A wrong item changes nothing, and says why.
        var wrong = await Assert.ThrowsAsync<PortalClientException>(() => client.AddItemAsync(id, new NewItemRequest("bible", Reference: "Nowhere 99"), Ct));
        Assert.Equal(PortalFailure.Refused, wrong.Failure);
        Assert.Equal("'Nowhere 99' was not found in Test Bible.", wrong.Message);

        var moved = await client.MoveItemAsync(id, 5, 1, Ct);
        Assert.Equal(["countdown", "overview", "song", "bible", "text"], moved.Items.Select(i => i.Kind));
        var removed = await client.RemoveItemAsync(id, 2, moved.Items[1].Title, Ct);
        Assert.Equal(["countdown", "song", "bible", "text"], removed.Items.Select(i => i.Kind));

        // The title shown on the phone no longer matches: nothing is removed.
        Assert.Equal(PortalFailure.Changed, (await Assert.ThrowsAsync<PortalClientException>(() => client.RemoveItemAsync(id, 2, "Something else", Ct))).Failure);
        Assert.Equal(PortalFailure.Changed, (await Assert.ThrowsAsync<PortalClientException>(() => client.MoveItemAsync(id, 9, 1, Ct))).Failure);
        Assert.Equal(4, (await client.ScheduleAsync(id, Ct)).Items.Count);

        // Date, title and status.
        var renamed = await client.ChangeScheduleAsync(id, new ScheduleChangeRequest(day.AddDays(1), "Evening service"), Ct);
        Assert.Equal((day.AddDays(1), "Evening service", ScheduleStatus.Draft, "Mark Member"), (renamed.Date, renamed.Title, renamed.Status, renamed.ModifiedBy));
        var ready = await client.ChangeScheduleAsync(id, new ScheduleChangeRequest(Status: ScheduleStatus.Final), Ct);
        Assert.Equal(ScheduleStatus.Final, ready.Status);

        // A ready schedule is what the church computers show: nothing of it changes until it is a draft again.
        const string IsReady = "This schedule is ready. Put it back to draft first to change it.";
        async Task RefusedAsync(Func<Task> change)
        {
            var refused = await Assert.ThrowsAsync<PortalClientException>(change);
            Assert.Equal((PortalFailure.Changed, IsReady), (refused.Failure, refused.Message));
        }

        await RefusedAsync(() => client.AddItemAsync(id, new NewItemRequest("countdown", Minutes: 5), Ct));
        await RefusedAsync(() => client.MoveItemAsync(id, 1, 2, Ct));
        await RefusedAsync(() => client.RemoveItemAsync(id, 1, ready.Items[0].Title, Ct));
        await RefusedAsync(() => client.AddFileAsync(id, "Order.pdf", "application/pdf", "%PDF-1.4"u8.ToArray(), Ct));
        await RefusedAsync(() => client.ChangeScheduleAsync(id, new ScheduleChangeRequest(Title: "Another name"), Ct));
        await RefusedAsync(() => client.ChangeScheduleAsync(id, new ScheduleChangeRequest(Title: "Another name", Status: ScheduleStatus.Final), Ct));
        var same = await client.ScheduleAsync(id, Ct);
        Assert.Equal(ready.Items.Select(i => i.Title), same.Items.Select(i => i.Title));
        Assert.Equal(("Evening service", ScheduleStatus.Final), (same.Title, same.Status));

        // Going back to draft may take a new title along: that is the step back itself.
        var reopened = await client.ChangeScheduleAsync(id, new ScheduleChangeRequest(Title: "Evening service", Status: ScheduleStatus.Draft), Ct);
        Assert.Equal(ScheduleStatus.Draft, reopened.Status);
        Assert.Equal("Evening service", (await client.ChangeScheduleAsync(id, new ScheduleChangeRequest(), Ct)).Title);

        // Tasks.
        var withTask = await client.AddRoleAsync(id, new NewRoleRequest("Sound", mark.Id), Ct);
        var task = Assert.Single(withTask.Roles);
        Assert.Equal(("Sound", "Mark Member", true), (task.Role, task.PersonName, task.Mine));
        Assert.Equal(2, (await client.AddRoleAsync(id, new NewRoleRequest("Reader", PersonName: "Guest Reader"), Ct)).Roles.Count);

        // Notes on the schedule, and notes between members; the owner worked on nothing yet, so only notes reach her.
        await WithAsync<NoteService>(web, n => n.CommentAsync(owner.Id, id, "Please add the offering song", null, Ct));
        web.Mail.Sent.Clear();
        var commented = await client.CommentAsync(id, "Will do", Ct);
        Assert.Equal([("Olivia Owner", false), ("Mark Member", true)], commented.Comments.Select(c => (c.AuthorName, c.Mine)));
        Assert.Equal(new Uri($"http://localhost/schedules/{id}"), Assert.Single(web.Mail.Sent).Link);
        await client.SendNoteAsync(new NewNoteRequest(owner.Id, "Can you check the order?", id), Ct);
        await WithAsync<NoteService>(web, n => n.SendAsync(owner.Id, mark.Id, "Looks good", id, null, Ct));

        var overview = await client.OverviewAsync(Ct);
        Assert.Equal("Evening service", Assert.Single(overview.Coming).Title);
        Assert.Equal(("Sound", id), (Assert.Single(overview.Tasks).Role, overview.Tasks[0].ScheduleId));
        var unread = Assert.Single(overview.UnreadNotes);
        Assert.Equal(("Olivia Owner", "Looks good", true), (unread.AuthorName, unread.Text, unread.ToMe));
        Assert.Equal(2, (await client.NotesAsync(Ct)).Count);
        await client.MarkNoteReadAsync(unread.Id, Ct);
        Assert.Empty((await client.OverviewAsync(Ct)).UnreadNotes);
        await client.DeleteNoteAsync(unread.Id, Ct);
        Assert.Equal("Can you check the order?", Assert.Single(await client.NotesAsync(Ct)).Text);

        // What the member wrote or was given, they may remove.
        await client.DeleteCommentAsync(commented.Comments[1].Id, Ct);
        await client.RemoveRoleAsync(task.Id, Ct);
        var after = await client.ScheduleAsync(id, Ct);
        Assert.Equal(("Reader", "Please add the offering song"), (Assert.Single(after.Roles).Role, Assert.Single(after.Comments).Text));
        Assert.Equal(PortalFailure.Refused, (await Assert.ThrowsAsync<PortalClientException>(() => client.DeleteCommentAsync(after.Comments[0].Id, Ct))).Failure);

        // The lists.
        Assert.Equal("Evening service", Assert.Single(await client.SchedulesAsync(cancellationToken: Ct)).Title);
        Assert.Empty(await client.SchedulesAsync(day.AddDays(5), day.AddDays(9), Ct));
        Assert.Null(after.ShareLink);
        await WithAsync<SharingService, string>(web, s => s.ShareAsync(owner.Id, id, Ct));
        Assert.StartsWith($"share/{id}/", (await client.ScheduleAsync(id, Ct)).ShareLink, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_schedule_starts_from_a_template_and_usage_is_reported()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        var owner = await OwnerAsync(web);
        var source = await WithAsync<ScheduleService, Guid>(web, s => s.CreateWithItemsAsync(owner.Id, new DateOnly(2026, 1, 4), "Usual", [new Core.Schedules.TextItem("Welcome", "Welcome")], Ct));
        var template = await WithAsync<ScheduleService, Guid>(web, s => s.SaveTemplateAsync(owner.Id, source, "Sunday morning", Ct));
        using var phone = await FakePhone.LinkedAsync(web, owner.Id);

        var offered = Assert.Single((await phone.Client.ChoicesAsync(Ct)).Templates);
        Assert.Equal((template, "Sunday morning", 1), (offered.Id, offered.Name, offered.ItemCount));
        var made = await phone.Client.CreateScheduleAsync(new NewScheduleRequest(new DateOnly(2027, 2, 7), "First Sunday", template), Ct);
        Assert.Equal("Welcome", Assert.Single(made.Items).Title);

        // A church computer noted two uses of a song.
        var now = DateTimeOffset.UtcNow;
        await WithAsync<AppLinkService>(web, async links =>
        {
            var verifier = new string('d', 50);
            var code = await links.CreateCodeAsync(owner.Id, "Church PC", "http://127.0.0.1:5000/callback", Secrets.PkceChallenge(verifier), Ct);
            var tokens = await links.ExchangeCodeAsync(code, verifier, "http://127.0.0.1:5000/callback", SyncApi.DesktopClientId, Ct);
            var app = (await links.AuthenticateAsync(tokens.AccessToken, Ct))!;
            await WithAsync<SyncService>(web, sync => sync.SyncUsageAsync(app, new UsageSyncRequest(0,
            [
                new SongUseDto(Guid.NewGuid(), null, "Silent Night", "Mohr", "27333", string.Empty, now.AddDays(-10)),
                new SongUseDto(Guid.NewGuid(), null, "Silent Night", "Mohr", "27333", string.Empty, now.AddDays(-3)),
            ]), Ct));
        });

        var usage = await phone.Client.UsageAsync(cancellationToken: Ct);
        Assert.Equal((2, DateOnly.FromDateTime(now.UtcDateTime)), (usage.TotalUses, usage.To));
        var row = Assert.Single(usage.Songs);
        Assert.Equal(("Silent Night", "27333", 2), (row.Title, row.Ccli, row.Times));
        var day = DateOnly.FromDateTime(now.UtcDateTime);
        Assert.Equal(1, (await phone.Client.UsageAsync(day.AddDays(-5), day, Ct)).TotalUses);
        Assert.Equal(PortalFailure.Refused, (await Assert.ThrowsAsync<PortalClientException>(() => phone.Client.UsageAsync(day, day.AddDays(-1), Ct))).Failure);
    }

    [Fact]
    public async Task Standard_presentations_are_listed_added_and_made_from_the_phone()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        var owner = await OwnerAsync(web);
        using var phone = await FakePhone.LinkedAsync(web, owner.Id);
        var id = (await phone.Client.CreateScheduleAsync(new NewScheduleRequest(new DateOnly(2027, 3, 7), "Morning service"), Ct)).Id;
        Assert.Empty((await phone.Client.ChoicesAsync(Ct)).Presentations!);

        // A presentation shared from the phone is kept as a standard presentation, and then added from the list.
        var detail = await phone.Client.AddFileAsync(id, "Order.pdf", "application/pdf", "%PDF-1.4"u8.ToArray(), Ct);
        Assert.True(detail.Items[0].CanBeStandard);
        detail = await phone.Client.MakeStandardAsync(id, 1, "Order.pdf", Ct);
        Assert.False(detail.Items[0].CanBeStandard);
        Assert.Equal(["Order.pdf"], (await phone.Client.ChoicesAsync(Ct)).Presentations);
        detail = await phone.Client.AddStandardPresentationAsync(id, "Order.pdf", Ct);
        Assert.Equal(["presentation", "presentation"], detail.Items.Select(i => i.Kind));
        Assert.Null(detail.LockedBy);

        var refused = await Assert.ThrowsAsync<PortalClientException>(() => phone.Client.AddStandardPresentationAsync(id, "none.pdf", Ct));
        Assert.Equal(PortalFailure.Refused, refused.Failure);
        Assert.Contains("no longer in the library", refused.Message, StringComparison.Ordinal);
        Assert.Equal(PortalFailure.Changed, (await Assert.ThrowsAsync<PortalClientException>(() => phone.Client.MakeStandardAsync(id, 1, "Another title", Ct))).Failure);

        // A portal from before standard presentations does not name them: the app then leaves the choice out.
        Assert.Null(System.Text.Json.JsonSerializer.Deserialize("""{"templates":[],"bibles":[],"people":[]}""", MemberJsonContext.Default.MemberChoicesDto)!.Presentations);
    }

    [Fact]
    public async Task A_file_shared_from_the_phone_is_added_to_a_schedule()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        var owner = await OwnerAsync(web);
        var mark = await AddMemberAsync(web, owner);
        using var phone = await FakePhone.LinkedAsync(web, mark.Id);
        var id = (await phone.Client.CreateScheduleAsync(new NewScheduleRequest(new DateOnly(2027, 3, 7), "Morning service"), Ct)).Id;
        await phone.Client.AddItemAsync(id, new NewItemRequest("text", Text: "Welcome"), Ct);
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];

        // A picture goes to the end, under its own name: a folder from the phone, or a type it made up, changes nothing.
        var detail = await phone.Client.AddFileAsync(id, "/storage/emulated/0/DCIM/Flowers & candles.png", "not a type", png, Ct);
        Assert.Equal(["text", "image"], detail.Items.Select(i => i.Kind));
        Assert.Equal("Flowers & candles.png", detail.Items[1].Title);
        Assert.Null(detail.LockedBy);
        var stored = await WithAsync<ScheduleService, ScheduleDetail>(web, s => s.GetAsync(owner.Id, id, Ct));
        var (path, name) = ScheduleService.FileOf(stored.Items[1]);
        Assert.Equal("Flowers & candles.png", name);
        var fileId = Cantibeam.Portal.Services.Storage.OrganisationFiles.FileIdOf(path)!.Value;
        var opened = await WithAsync<ScheduleService, (Stream Content, string FileName, string ContentType)?>(web, s => s.OpenFileAsync(owner.Id, id, fileId, Ct));
        await using (var content = opened!.Value.Content)
        {
            using var bytes = new MemoryStream();
            await content.CopyToAsync(bytes, Ct);
            Assert.Equal(png, bytes.ToArray());
        }

        // A PDF becomes a presentation.
        Assert.Equal("presentation", (await phone.Client.AddFileAsync(id, "Order.pdf", "application/pdf", "%PDF-1.4"u8.ToArray(), Ct)).Items[^1].Kind);

        // What Cantibeam cannot show is refused, with nothing kept and the schedule left free.
        foreach (var other in new[] { "notes.txt", "", "program.exe" })
        {
            var refused = await Assert.ThrowsAsync<PortalClientException>(() => phone.Client.AddFileAsync(id, other, "text/plain", [1, 2, 3], Ct));
            Assert.Equal(PortalFailure.Refused, refused.Failure);
            Assert.Contains("cannot show this kind of file", refused.Message, StringComparison.Ordinal);
        }

        Assert.Equal(3, (await phone.Client.ScheduleAsync(id, Ct)).Items.Count);
        Assert.Equal(PortalFailure.Refused, (await Assert.ThrowsAsync<PortalClientException>(() => phone.Client.AddFileAsync(Guid.NewGuid(), "a.png", "image/png", png, Ct))).Failure);

        // While someone edits the schedule on the portal the file waits.
        await WithAsync<ScheduleService, LockResult>(web, s => s.AcquireLockAsync(owner.Id, id, Ct));
        var busy = await Assert.ThrowsAsync<PortalClientException>(() => phone.Client.AddFileAsync(id, "later.png", "image/png", png, Ct));
        Assert.Equal(PortalFailure.Changed, busy.Failure);
        Assert.Contains("Olivia Owner", busy.Message, StringComparison.Ordinal);
        await WithAsync<ScheduleService>(web, s => s.ReleaseLockAsync(owner.Id, id, Ct));
        Assert.Equal(4, (await phone.Client.AddFileAsync(id, "later.png", "image/png", png, Ct)).Items.Count);
    }

    [Fact]
    public async Task Refusals_come_in_the_members_language_and_never_break_someone_elses_editing()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        var owner = await OwnerAsync(web);
        var mark = await AddMemberAsync(web, owner);
        await WithAsync<MemberService>(web, m => m.UpdateProfileAsync(mark.Id, "Mark Member", "nl", null, Ct));
        using var phone = await FakePhone.LinkedAsync(web, mark.Id);
        var id = (await phone.Client.CreateScheduleAsync(new NewScheduleRequest(new DateOnly(2027, 3, 7), "Dienst"), Ct)).Id;

        var empty = await Assert.ThrowsAsync<PortalClientException>(() => phone.Client.CommentAsync(id, "  ", Ct));
        Assert.Equal((PortalFailure.Refused, PortalText.T("nl", "Write something in the note.")), (empty.Failure, empty.Message));
        Assert.NotEqual("Write something in the note.", empty.Message);
        Assert.Equal(PortalFailure.Refused, (await Assert.ThrowsAsync<PortalClientException>(() => phone.Client.ScheduleAsync(Guid.NewGuid(), Ct))).Failure);

        // The owner is editing on the portal: the phone changes nothing, and reads who has it.
        await WithAsync<ScheduleService, LockResult>(web, s => s.AcquireLockAsync(owner.Id, id, Ct));
        Assert.Equal("Olivia Owner", (await phone.Client.ScheduleAsync(id, Ct)).LockedBy);
        var busy = await Assert.ThrowsAsync<PortalClientException>(() => phone.Client.AddItemAsync(id, new NewItemRequest("text", Text: "Hallo"), Ct));
        Assert.Equal(PortalFailure.Changed, busy.Failure);
        Assert.Contains("Olivia Owner", busy.Message, StringComparison.Ordinal);
        Assert.Equal(PortalFailure.Changed, (await Assert.ThrowsAsync<PortalClientException>(() => phone.Client.ChangeScheduleAsync(id, new ScheduleChangeRequest(Status: ScheduleStatus.Final), Ct))).Failure);
        await WithAsync<ScheduleService>(web, s => s.ReleaseLockAsync(owner.Id, id, Ct));

        // The member's own editor on the portal is open: the phone waits for it too.
        await WithAsync<ScheduleService, LockResult>(web, s => s.AcquireLockAsync(mark.Id, id, Ct));
        Assert.Null((await phone.Client.ScheduleAsync(id, Ct)).LockedBy);
        Assert.Equal(PortalFailure.Changed, (await Assert.ThrowsAsync<PortalClientException>(() => phone.Client.AddItemAsync(id, new NewItemRequest("text", Text: "Hallo"), Ct))).Failure);
        await WithAsync<ScheduleService>(web, s => s.ReleaseLockAsync(mark.Id, id, Ct));
        Assert.Single((await phone.Client.AddItemAsync(id, new NewItemRequest("text", Text: "Hallo"), Ct)).Items);

        // Requests the app would never send.
        using var raw = new HttpClient(web.Services.GetRequiredService<IServer>() is TestServer server ? server.CreateHandler() : throw new InvalidOperationException()) { BaseAddress = FakePhone.PortalAddress };
        var token = (await WithAsync<AppLinkService, TokenResponseDto>(web, async links =>
        {
            var verifier = new string('r', 50);
            var code = await links.CreateCodeAsync(mark.Id, "Raw", MemberApi.MobileRedirect, Secrets.PkceChallenge(verifier), MemberApi.MobileClientId, Ct);
            return await links.ExchangeCodeAsync(code, verifier, MemberApi.MobileRedirect, MemberApi.MobileClientId, Ct);
        })).AccessToken;
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(raw, "/api/v1/member/schedules?from=yesterday", token));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(raw, "/api/v1/member/usage?to=13-2027", token));
        foreach (var path in new[] { "schedules", $"schedules/{id}/items", $"schedules/{id}/items/move", $"schedules/{id}/roles", $"schedules/{id}/comments", "notes" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/v1/member/" + path, UriKind.Relative)) { Content = new StringContent("not json", System.Text.Encoding.UTF8, "application/json") };
            request.Headers.Authorization = WebFixture.Bearer(token);
            using var response = await raw.SendAsync(request, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        using var patch = new HttpRequestMessage(HttpMethod.Patch, new Uri($"/api/v1/member/schedules/{id}", UriKind.Relative)) { Content = new StringContent("null", System.Text.Encoding.UTF8, "application/json") };
        patch.Headers.Authorization = WebFixture.Bearer(token);
        using var patched = await raw.SendAsync(patch, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, patched.StatusCode);
    }

    [Fact]
    public async Task The_phone_asks_for_songs_that_fit_a_theme_when_the_organisation_has_an_ai_service()
    {
        await using var web = await WebFixture.CreateAsync(settings: new Dictionary<string, string?> { ["Portal:AllowPrivateAiAddresses"] = "true" });
        await web.RegisterAsync();
        var owner = await OwnerAsync(web);
        var grace = await WithAsync<SongLibraryService, Guid>(web, s => s.SaveAsync(owner.Id, new Song { Title = "Amazing Grace", Author = "John Newton", SongBook = "Hymns", SongNumber = "12", Lyrics = "Amazing grace" }, Ct));
        using var phone = await FakePhone.LinkedAsync(web, owner.Id, "Olivia's phone");
        var client = phone.Client;

        // Without an AI service the app does not offer it, and the portal refuses with the reason.
        Assert.False((await client.OverviewAsync(Ct)).Profile.HasAi);
        var refused = await Assert.ThrowsAsync<PortalClientException>(() => client.SuggestSongsAsync("Grace", cancellationToken: Ct));
        Assert.StartsWith("Suggesting songs needs an AI service.", refused.Message, StringComparison.Ordinal);

        using var ai = new FakeAiServer("""{"songs":[{"id":1,"score":9,"reason":"Sings of grace."}]}""");
        await WithAsync<OrganisationService, bool>(web, async o =>
        {
            await o.UpdateAiAsync(owner.Id, new AiSettings("Custom", "test", ai.BaseUrl, null), Ct);
            return true;
        });
        Assert.True((await client.OverviewAsync(Ct)).Profile.HasAi);
        var found = Assert.Single(await client.SuggestSongsAsync("Grace", "for children", Ct));
        Assert.Equal(new MemberSuggestionDto(grace, "Amazing Grace", "John Newton", "Hymns 12", "Sings of grace."), found);
        await Assert.ThrowsAsync<PortalClientException>(() => client.SuggestSongsAsync(" ", cancellationToken: Ct));
    }
}
