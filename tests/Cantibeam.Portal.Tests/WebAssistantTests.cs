using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cantibeam.Core.Songs;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services.Library;
using Cantibeam.Portal.Services.Organisations;
using Cantibeam.Portal.Services.Planning;
using Cantibeam.Portal.Services.Security;
using Cantibeam.Sync.Contracts;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace Cantibeam.Portal.Tests;

/// <summary>The MCP server over HTTP: discovery, client registration, consent, and the tools with a real token.</summary>
public sealed class WebAssistantTests
{
    private const string Redirect = "https://claude.example/api/callback";
    private static readonly string Verifier = new('m', 60);

    private static readonly string[] EvilRedirect = ["http://evil.example/cb"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("/oauth/authorize", "https://claude.example/cb", " https://claude.example")]
    [InlineData("/oauth/authorize", "http://localhost:33418/callback", " http://localhost:33418")]
    [InlineData("/oauth/authorize", "http://127.0.0.1:5000/cb", "")]
    [InlineData("/oauth/authorize", "http://[::1]:5000/cb", "")]
    [InlineData("/oauth/authorize", "https://[::1]/cb", "")]
    [InlineData("/oauth/authorize", "http://evil.example/cb", "")]
    [InlineData("/oauth/authorize", "not an address", "")]
    [InlineData("/privacy", "https://claude.example/cb", "")]
    public void The_consent_page_allows_only_a_clean_assistant_origin(string path, string redirect, string expected)
    {
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        context.Request.Path = path;
        context.Request.QueryString = Microsoft.AspNetCore.Http.QueryString.Create("redirect_uri", redirect);

        Assert.Equal(expected, Infrastructure.SecurityHeaders.ConsentRedirectOrigin(context.Request));
        Assert.DoesNotContain("[::1]", Infrastructure.SecurityHeaders.Policy, StringComparison.Ordinal);
    }

    private static async Task<PortalUser> OwnerAsync(WebFixture web)
    {
        await using var scope = web.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<PortalUser>>().FindByEmailAsync("olivia@example.org"))!;
    }

    private static async Task SetAssistantsAsync(WebFixture web, bool enabled)
    {
        var owner = await OwnerAsync(web);
        await using var scope = web.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<OrganisationService>().SetMcpEnabledAsync(owner.Id, enabled, Ct);
    }

    private static async Task<JsonObject> JsonAsync(HttpResponseMessage response) =>
        (JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct)) as JsonObject)!;

    private static async Task<string> RegisterClientAsync(WebFixture web)
    {
        using var response = await web.Client.PostAsJsonAsync(new Uri("/oauth/register", UriKind.Relative),
            new { client_name = "Claude", redirect_uris = new[] { Redirect }, token_endpoint_auth_method = "none" }, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = await JsonAsync(response);
        Assert.Equal("Claude", json["client_name"]!.GetValue<string>());
        Assert.Equal(Redirect, json["redirect_uris"]![0]!.GetValue<string>());
        return json["client_id"]!.GetValue<string>();
    }

    private static string AuthorizePath(string clientId, string redirect = Redirect) =>
        $"/oauth/authorize?client_id={clientId}&redirect_uri={Uri.EscapeDataString(redirect)}&response_type=code" +
        $"&code_challenge={Secrets.PkceChallenge(Verifier)}&code_challenge_method=S256&state=abc&resource={Uri.EscapeDataString("http://localhost/mcp")}";

    /// <summary>Registers, approves and exchanges the code, as an AI system does; returns the access token.</summary>
    private static async Task<string> ConnectAsync(WebFixture web)
    {
        var clientId = await RegisterClientAsync(web);
        string location;
        using (var consent = await web.PostFormAsync(AuthorizePath(clientId), "consent", new Dictionary<string, string> { ["Decision"] = "allow" }))
        {
            Assert.Equal(HttpStatusCode.Redirect, consent.StatusCode);
            location = consent.Headers.Location!.OriginalString;
        }

        Assert.StartsWith(Redirect + "?code=", location, StringComparison.Ordinal);
        var code = Uri.UnescapeDataString(location.Split("code=")[1].Split('&')[0]);
        using var token = await web.Client.PostAsync(new Uri("/oauth/token", UriKind.Relative), new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["code_verifier"] = Verifier,
            ["redirect_uri"] = Redirect,
            ["client_id"] = clientId,
        }), Ct);
        Assert.Equal(HttpStatusCode.OK, token.StatusCode);
        return (await token.Content.ReadFromJsonAsync(SyncJsonContext.Default.TokenResponseDto, Ct))!.AccessToken;
    }

    // Sends one JSON-RPC message to the MCP endpoint and returns the answer (plain JSON or one server-sent event).
    private static async Task<(HttpResponseMessage Response, JsonObject? Body)> McpAsync(WebFixture web, string? token, string method, object? parameters = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/mcp", UriKind.Relative))
        {
            Content = new StringContent(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method, @params = parameters ?? new { } }), Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        request.Headers.Add("MCP-Protocol-Version", "2025-06-18");
        if (token is not null)
        {
            request.Headers.Authorization = WebFixture.Bearer(token);
        }

        var response = await web.Client.SendAsync(request, Ct);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            return (response, null);
        }

        var text = await response.Content.ReadAsStringAsync(Ct);
        var data = text.Split('\n').FirstOrDefault(l => l.StartsWith("data:", StringComparison.Ordinal))?["data:".Length..] ?? text;
        return (response, JsonNode.Parse(data) as JsonObject);
    }

    private static async Task<JsonObject> CallAsync(WebFixture web, string token, string tool, object arguments)
    {
        var (response, body) = await McpAsync(web, token, "tools/call", new { name = tool, arguments });
        using (response)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return body!["result"]!.AsObject();
        }
    }

    private static string Text(JsonObject result) => result["content"]![0]!["text"]!.GetValue<string>();

    [Fact]
    public async Task Discovery_documents_point_mcp_clients_to_the_sign_in()
    {
        await using var web = await WebFixture.CreateAsync();
        using var resource = await web.Client.GetAsync(new Uri("/.well-known/oauth-protected-resource", UriKind.Relative), Ct);
        var json = await JsonAsync(resource);
        Assert.Equal("http://localhost/mcp", json["resource"]!.GetValue<string>());
        Assert.Equal("http://localhost", json["authorization_servers"]![0]!.GetValue<string>());
        using var suffixed = await web.Client.GetAsync(new Uri("/.well-known/oauth-protected-resource/mcp", UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.OK, suffixed.StatusCode);

        using var server = await web.Client.GetAsync(new Uri("/.well-known/oauth-authorization-server", UriKind.Relative), Ct);
        json = await JsonAsync(server);
        Assert.Equal("http://localhost", json["issuer"]!.GetValue<string>());
        Assert.Equal("http://localhost/oauth/authorize", json["authorization_endpoint"]!.GetValue<string>());
        Assert.Equal("http://localhost/oauth/token", json["token_endpoint"]!.GetValue<string>());
        Assert.Equal("http://localhost/oauth/register", json["registration_endpoint"]!.GetValue<string>());
        Assert.Equal("S256", json["code_challenge_methods_supported"]![0]!.GetValue<string>());

        // Without a token the MCP endpoint says where to start.
        var (anonymous, _) = await McpAsync(web, null, "tools/list");
        using (anonymous)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
            Assert.Equal("Bearer resource_metadata=\"http://localhost/.well-known/oauth-protected-resource\"", anonymous.Headers.WwwAuthenticate.ToString());
        }

        var (badToken, _) = await McpAsync(web, "nonsense", "tools/list");
        using (badToken)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, badToken.StatusCode);
            Assert.StartsWith("Bearer error=\"invalid_token\"", badToken.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task The_public_url_is_used_in_the_discovery_documents()
    {
        await using var web = await WebFixture.CreateAsync(settings: new Dictionary<string, string?> { ["Portal:PublicUrl"] = "https://portal.example.org" });
        using var resource = await web.Client.GetAsync(new Uri("/.well-known/oauth-protected-resource", UriKind.Relative), Ct);
        Assert.Equal("https://portal.example.org/mcp", (await JsonAsync(resource))["resource"]!.GetValue<string>());
    }

    [Fact]
    public async Task Registration_accepts_public_clients_only()
    {
        await using var web = await WebFixture.CreateAsync();
        async Task<string> RefusedAsync(HttpContent content)
        {
            using var response = await web.Client.PostAsync(new Uri("/oauth/register", UriKind.Relative), content, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            return (await JsonAsync(response))["error"]!.GetValue<string>();
        }

        Assert.Equal("invalid_client_metadata", await RefusedAsync(new StringContent("not json", Encoding.UTF8, "application/json")));
        Assert.Equal("invalid_client_metadata", await RefusedAsync(new StringContent("[1]", Encoding.UTF8, "application/json")));
        Assert.Equal("invalid_client_metadata", await RefusedAsync(new StringContent(new string(' ', 20_000) + "{}", Encoding.UTF8, "application/json")));
        Assert.Equal("invalid_client_metadata", await RefusedAsync(JsonContent.Create(new { redirect_uris = new[] { Redirect }, token_endpoint_auth_method = "client_secret_basic" })));
        Assert.Equal("invalid_redirect_uri", await RefusedAsync(JsonContent.Create(new { client_name = "x" })));
        Assert.Equal("invalid_redirect_uri", await RefusedAsync(JsonContent.Create(new { redirect_uris = new object[] { 5 } })));
        Assert.Equal("invalid_redirect_uri", await RefusedAsync(JsonContent.Create(new { redirect_uris = EvilRedirect })));
        Assert.StartsWith("mcp-", await RegisterClientAsync(web), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_consent_page_asks_for_an_assistant_and_allows_its_redirect()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        var clientId = await RegisterClientAsync(web);

        // Off: the page explains and offers no approval.
        var (status, page) = await web.GetAsync(AuthorizePath(clientId));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("Connect an AI assistant", page, StringComparison.Ordinal);
        Assert.Contains("Claude asks to work in St. Example as you.", page, StringComparison.Ordinal);
        Assert.Contains("AI assistants are not turned on for your organisation.", page, StringComparison.Ordinal);
        Assert.DoesNotContain("value=\"allow\"", page, StringComparison.Ordinal);

        await SetAssistantsAsync(web, true);
        using (var get = await web.Client.GetAsync(new Uri(AuthorizePath(clientId), UriKind.Relative), Ct))
        {
            var csp = get.Headers.GetValues("Content-Security-Policy").Single();
            Assert.EndsWith("form-action 'self' http://127.0.0.1:* https://claude.example", csp, StringComparison.Ordinal);
            var html = await get.Content.ReadAsStringAsync(Ct);
            Assert.Contains("After approval you go back to claude.example.", html, StringComparison.Ordinal);
            Assert.Contains("value=\"allow\"", html, StringComparison.Ordinal);
        }

        // Only the consent page widens the policy, and only with an https origin.
        using (var other = await web.Client.GetAsync(new Uri("/privacy?redirect_uri=https%3A%2F%2Fclaude.example%2F", UriKind.Relative), Ct))
        {
            Assert.EndsWith("http://127.0.0.1:*", other.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        }

        using (var injected = await web.Client.GetAsync(new Uri("/oauth/authorize?redirect_uri=" + Uri.EscapeDataString("javascript:alert(1);script-src *"), UriKind.Relative), Ct))
        {
            Assert.EndsWith("http://127.0.0.1:*", injected.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        }

        using var declined = await web.PostFormAsync(AuthorizePath(clientId), "consent", new Dictionary<string, string> { ["Decision"] = "deny" });
        Assert.Equal(Redirect + "?error=access_denied&state=abc", declined.Headers.Location!.OriginalString);
        Assert.Contains("This link request is not valid", (await web.GetAsync(AuthorizePath(clientId, "https://evil.example/cb"))).Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_assistant_plans_a_service_through_the_mcp_server()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        await SetAssistantsAsync(web, true);
        var owner = await OwnerAsync(web);
        Guid songId;
        await using (var scope = web.Services.CreateAsyncScope())
        {
            songId = await scope.ServiceProvider.GetRequiredService<SongLibraryService>().SaveAsync(owner.Id, new Song { Title = "Amazing Grace", Lyrics = "Amazing grace" }, Ct);
        }

        var token = await ConnectAsync(web);

        var (initialised, init) = await McpAsync(web, token, "initialize", new
        {
            protocolVersion = "2025-06-18",
            capabilities = new { },
            clientInfo = new { name = "test", version = "1.0" },
        });
        using (initialised)
        {
            Assert.Equal("Cantibeam Portal", init!["result"]!["serverInfo"]!["name"]!.GetValue<string>());
        }

        var (listed, tools) = await McpAsync(web, token, "tools/list");
        using (listed)
        {
            var names = tools!["result"]!["tools"]!.AsArray().Select(t => t!["name"]!.GetValue<string>()).Order(StringComparer.Ordinal).ToList();
            Assert.Equal(["add_schedule_items", "add_song", "create_schedule", "get_schedule", "get_song", "get_song_statistics", "list_bibles", "list_media", "list_schedules", "move_schedule_item", "search_songs", "update_schedule"], names);
            Assert.DoesNotContain(names, n => n.Contains("delete", StringComparison.Ordinal) || n.Contains("remove", StringComparison.Ordinal));
        }

        Assert.Contains("Amazing Grace", Text(await CallAsync(web, token, "search_songs", new { query = "grace" })), StringComparison.Ordinal);
        Assert.Contains("Amazing grace", Text(await CallAsync(web, token, "get_song", new { id = songId })), StringComparison.Ordinal);
        Assert.Contains("Blessed Assurance", Text(await CallAsync(web, token, "add_song", new { title = "Blessed Assurance", lyrics = "Blessed assurance", translations = new Dictionary<string, string> { ["Nederlands"] = "Gezegende zekerheid" } })), StringComparison.Ordinal);
        Assert.Equal("[]", Text(await CallAsync(web, token, "list_bibles", new { })));
        Assert.Equal("[]", Text(await CallAsync(web, token, "list_media", new { })));
        Assert.Contains("\"from\":\"2026-01-01\",\"to\":\"2026-12-31\",\"totalUses\":0,\"songs\":[]", Text(await CallAsync(web, token, "get_song_statistics", new { from = "2026-01-01", to = "2026-12-31" })), StringComparison.Ordinal);
        Assert.Contains("to must not be before from", Text(await CallAsync(web, token, "get_song_statistics", new { from = "2026-12-31", to = "2026-01-01" })), StringComparison.Ordinal);

        var created = await CallAsync(web, token, "create_schedule", new
        {
            date = "2027-01-03",
            title = "Morning service",
            items = new object[] { new { type = "text", title = "Welcome", text = "Welcome!" }, new { type = "song", songId } },
        });
        var id = JsonNode.Parse(Text(created))!["id"]!.GetValue<Guid>();
        await CallAsync(web, token, "add_schedule_items", new { id, items = new object[] { new { type = "countdown", minutes = 5 } }, position = 1 });
        await CallAsync(web, token, "move_schedule_item", new { id, from = 1, to = 3 });
        await CallAsync(web, token, "update_schedule", new { id, title = "Evening service", date = "2027-01-10", status = "final" });
        Assert.Contains("Evening service", Text(await CallAsync(web, token, "list_schedules", new { from = "2027-01-01", to = "2027-12-31" })), StringComparison.Ordinal);
        Assert.Contains("\"position\":3", Text(await CallAsync(web, token, "get_schedule", new { id })), StringComparison.Ordinal);

        await using (var scope = web.Services.CreateAsyncScope())
        {
            var schedule = await scope.ServiceProvider.GetRequiredService<ScheduleService>().GetAsync(owner.Id, id, Ct);
            Assert.Equal(["Welcome", "Amazing Grace", "Countdown"], schedule.Items.Select(i => i.Title));
            Assert.Equal(("Evening service", new DateOnly(2027, 1, 10), ScheduleStatus.Final), (schedule.Title, schedule.Date, schedule.Status));
        }

        // Refusals come back as tool errors the assistant can read.
        var refused = await CallAsync(web, token, "add_schedule_items", new { id, items = new object[] { new { type = "image" } } });
        Assert.True(refused["isError"]!.GetValue<bool>());
        Assert.Contains("type must be song, bible, text, countdown or overview", Text(refused), StringComparison.Ordinal);
        Assert.Contains("is not a date", Text(await CallAsync(web, token, "list_schedules", new { from = "tomorrow" })), StringComparison.Ordinal);
        Assert.Contains("date is required", Text(await CallAsync(web, token, "create_schedule", new { date = "", title = "x" })), StringComparison.Ordinal);

        // The assistant's token is for the MCP server only.
        using (var sync = new HttpRequestMessage(HttpMethod.Get, new Uri("/api/v1/schedules", UriKind.Relative)))
        {
            sync.Headers.Authorization = WebFixture.Bearer(token);
            using var response = await web.Client.SendAsync(sync, Ct);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        // Turned off: the token stops working at once.
        await SetAssistantsAsync(web, false);
        var (off, _) = await McpAsync(web, token, "tools/list");
        using (off)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, off.StatusCode);
        }
    }

    [Fact]
    public async Task A_desktop_token_is_refused_by_the_mcp_server()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        var owner = await OwnerAsync(web);
        string token;
        await using (var scope = web.Services.CreateAsyncScope())
        {
            var links = scope.ServiceProvider.GetRequiredService<Services.Sync.AppLinkService>();
            var code = await links.CreateCodeAsync(owner.Id, "PC", "http://127.0.0.1:5000/cb", Secrets.PkceChallenge(Verifier), Ct);
            token = (await links.ExchangeCodeAsync(code, Verifier, "http://127.0.0.1:5000/cb", SyncApi.DesktopClientId, Ct)).AccessToken;
        }

        var (response, _) = await McpAsync(web, token, "tools/list");
        using (response)
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.StartsWith("Bearer error=\"insufficient_scope\"", response.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
        }
    }
}
