using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Cantibeam.App.Services;
using Cantibeam.Core.Settings;

namespace Cantibeam.App.Tests.Services;

/// <summary>The lyrics page and remote control over real HTTP on a free local port.</summary>
public sealed class RemoteServerTests : IAsyncDisposable
{
    private readonly List<RemoteCommand> _commands = [];
    private readonly RemoteServer _server;
    private readonly int _port = FakeAiServer.FreePort();

    public RemoteServerTests()
    {
        _server = new RemoteServer(command =>
        {
            lock (_commands)
            {
                _commands.Add(command);
            }

            return Task.CompletedTask;
        });
    }

    public async ValueTask DisposeAsync() => await _server.DisposeAsync();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private HttpClient Client(bool header = true)
    {
        var client = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer(), UseCookies = true }) { BaseAddress = new Uri($"http://127.0.0.1:{_port}/") };
        if (header)
        {
            client.DefaultRequestHeaders.Add("X-Cantibeam", "1");
        }

        return client;
    }

    private static Task<HttpResponseMessage> Login(HttpClient client, string? password) =>
        client.PostAsJsonAsync("api/login", new { password }, Ct);

    private static Task<HttpResponseMessage> Command(HttpClient client, string action, int index = -1) =>
        client.PostAsJsonAsync("api/command", new { action, index }, Ct);

    [Fact]
    public async Task Pages_are_served_with_their_texts_and_strict_headers()
    {
        await _server.StartAsync(_port, null);
        Assert.True(_server.IsRunning);
        Assert.Equal(_port, _server.Port);
        Assert.All(_server.Addresses, a => Assert.EndsWith($":{_port}/", a, StringComparison.Ordinal));

        using var client = Client();
        var lyrics = await client.GetAsync("", Ct);
        var html = await lyrics.Content.ReadAsStringAsync(Ct);
        Assert.Equal("text/html", lyrics.Content.Headers.ContentType?.MediaType);
        Assert.DoesNotContain("[[", html, StringComparison.Ordinal);
        Assert.Contains("lang=\"en\"", html, StringComparison.Ordinal);
        Assert.Equal("default-src 'self'; frame-ancestors 'none'; form-action 'self'", lyrics.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("nosniff", lyrics.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.False(lyrics.Headers.Contains("Server"));

        Assert.Contains("Sign in", await client.GetStringAsync("remote", Ct), StringComparison.Ordinal);
        var css = await client.GetAsync("style.css", Ct);
        Assert.Equal("text/css", css.Content.Headers.ContentType?.MediaType);
        Assert.Equal("text/javascript", (await client.GetAsync("lyrics.js", Ct)).Content.Headers.ContentType?.MediaType);
        Assert.Equal("text/javascript", (await client.GetAsync("remote.js", Ct)).Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("other", Ct)).StatusCode);
    }

    [Fact]
    public async Task Custom_html_goes_into_the_lyrics_page_with_a_looser_policy()
    {
        _server.LyricsCustomHtml = "<script src=\"https://stats.example/s.js\"></script>";
        await _server.StartAsync(_port, null);
        using var client = Client();
        var response = await client.GetAsync("", Ct);
        var html = await response.Content.ReadAsStringAsync(Ct);
        Assert.Contains("<script src=\"https://stats.example/s.js\"></script>\n</body>", html, StringComparison.Ordinal);
        Assert.Contains("script-src 'self' 'unsafe-inline' http: https:", response.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);

        // The remote control keeps the strict policy.
        var remote = await client.GetAsync("remote", Ct);
        Assert.DoesNotContain("stats.example", await remote.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal("default-src 'self'; frame-ancestors 'none'; form-action 'self'", remote.Headers.GetValues("Content-Security-Policy").Single());
    }

    [Fact]
    public async Task State_is_long_polled_until_it_changes()
    {
        await _server.StartAsync(_port, null);
        using var client = Client();
        _server.Publish(new { title = "First" });
        using var first = JsonDocument.Parse(await client.GetStringAsync("api/state", Ct));
        var version = first.RootElement.GetProperty("version").GetInt64();
        Assert.Equal("First", first.RootElement.GetProperty("state").GetProperty("title").GetString());

        // Asking with the current version waits for the next change.
        var waiting = client.GetStringAsync($"api/state?v={version}", Ct);
        await Task.Delay(200, Ct);
        Assert.False(waiting.IsCompleted);
        _server.Publish(new { title = "First" }); // The same state wakes nobody.
        await Task.Delay(100, Ct);
        Assert.False(waiting.IsCompleted);
        _server.Publish(new { title = "Second" });
        using var second = JsonDocument.Parse(await waiting);
        Assert.Equal(version + 1, second.RootElement.GetProperty("version").GetInt64());
        Assert.Equal("Second", second.RootElement.GetProperty("state").GetProperty("title").GetString());
    }

    [Fact]
    public async Task The_remote_needs_a_password_and_a_session()
    {
        var hash = RemotePassword.Hash("open sesame");
        await _server.StartAsync(_port, hash);
        using var client = Client();
        using var session = JsonDocument.Parse(await client.GetStringAsync("api/session", Ct));
        Assert.True(session.RootElement.GetProperty("passwordSet").GetBoolean());
        Assert.False(session.RootElement.GetProperty("signedIn").GetBoolean());

        Assert.Equal(HttpStatusCode.Forbidden, (await Command(client, "next")).StatusCode);

        // A form or link from another site cannot send the header.
        using var crossSite = Client(header: false);
        Assert.Equal(HttpStatusCode.Forbidden, (await Login(crossSite, "open sesame")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Command(crossSite, "next")).StatusCode);

        var wrong = await Login(client, "guess");
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Contains("Wrong password.", await wrong.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        var ok = await Login(client, "open sesame");
        Assert.Equal(HttpStatusCode.NoContent, ok.StatusCode);
        var cookie = ok.Headers.GetValues("Set-Cookie").Single();
        Assert.StartsWith(RemoteServer.CookieName + "=", cookie, StringComparison.Ordinal);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);

        using var signedIn = JsonDocument.Parse(await client.GetStringAsync("api/session", Ct));
        Assert.True(signedIn.RootElement.GetProperty("signedIn").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, (await Command(client, "slide", 2)).StatusCode);
        Assert.Equal(new RemoteCommand("slide", 2), Assert.Single(_commands));

        // Unknown or malformed commands are refused.
        Assert.Equal(HttpStatusCode.BadRequest, (await Command(client, "format c:")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("api/command", new StringContent("{nope", Encoding.UTF8, "application/json"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("api/command", new StringContent("null", Encoding.UTF8, "application/json"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("api/login", new StringContent("{nope", Encoding.UTF8, "application/json"), Ct)).StatusCode);
        Assert.Single(_commands);

        // A made-up session is not accepted.
        using var forged = Client();
        forged.DefaultRequestHeaders.Add("Cookie", RemoteServer.CookieName + "=made-up");
        Assert.Equal(HttpStatusCode.Forbidden, (await Command(forged, "next")).StatusCode);

        // Starting again with the same port and password (Options closed with OK) keeps everyone signed in.
        await _server.StartAsync(_port, hash);
        Assert.Equal(HttpStatusCode.NoContent, (await Command(client, "next")).StatusCode);

        // A new password restarts the server, which signs everyone out.
        await _server.StartAsync(_port, RemotePassword.Hash("open sesame"));
        Assert.Equal(HttpStatusCode.Forbidden, (await Command(client, "next")).StatusCode);
    }

    [Fact]
    public async Task Without_a_password_nobody_can_sign_in()
    {
        await _server.StartAsync(_port, null);
        using var client = Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(client, string.Empty)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Command(client, "next")).StatusCode);
    }

    [Fact]
    public async Task Too_many_wrong_passwords_lock_the_address_out()
    {
        await _server.StartAsync(_port, RemotePassword.Hash("right"));
        using var client = Client();
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await Login(client, "wrong")).StatusCode);
        }

        var locked = await Login(client, "right");
        Assert.Equal(HttpStatusCode.TooManyRequests, locked.StatusCode);
        Assert.Contains("Too many wrong passwords", await locked.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_port_in_use_throws_an_IOException_and_stopping_twice_is_harmless()
    {
        await _server.StartAsync(_port, null);
        await using var second = new RemoteServer(_ => Task.CompletedTask);
        await Assert.ThrowsAnyAsync<IOException>(() => second.StartAsync(_port, null));
        Assert.False(second.IsRunning);
        Assert.Empty(second.Addresses);

        await _server.StopAsync();
        await _server.StopAsync();
        Assert.False(_server.IsRunning);
    }
}
