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
    private readonly int _remotePort = OtherFreePort();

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

    private static int OtherFreePort()
    {
        // Two free ports that differ (each is found by asking the system for one).
        var first = FakeAiServer.FreePort();
        int second;
        do
        {
            second = FakeAiServer.FreePort();
        }
        while (second == first);
        return second;
    }

    /// <summary>A client for the lyrics page's port, or with <paramref name="remote"/> for the remote control's.</summary>
    private HttpClient Client(bool header = true, bool remote = false)
    {
        var client = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer(), UseCookies = true }) { BaseAddress = new Uri($"http://127.0.0.1:{(remote ? _remotePort : _port)}/") };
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
    public async Task The_lyrics_page_gets_the_live_picture_only_by_its_id()
    {
        var dir = Directory.CreateTempSubdirectory("cantibeam-picture-").FullName;
        try
        {
            await _server.StartAsync(_port, _remotePort, null);
            using var client = Client(header: false);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("api/picture", Ct)).StatusCode);

            var id = _server.OfferPicture(TestFiles.Png(Path.Combine(dir, "a.png"), 2560, 1440));
            Assert.Equal(id, _server.OfferPicture(Path.Combine(dir, "a.png")));
            using var answer = await client.GetAsync($"api/picture?id={id}", Ct);
            Assert.Equal("image/jpeg", answer.Content.Headers.ContentType!.MediaType);
            using var picture = new Avalonia.Media.Imaging.Bitmap(await answer.Content.ReadAsStreamAsync(Ct));
            Assert.Equal(new Avalonia.PixelSize(1280, 720), picture.PixelSize);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("api/picture?id=a.png", Ct)).StatusCode);

            // The next picture, one that cannot be read, and none at all.
            await File.WriteAllTextAsync(Path.Combine(dir, "b.png"), "no picture", Ct);
            var next = _server.OfferPicture(Path.Combine(dir, "b.png"));
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"api/picture?id={id}", Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"api/picture?id={next}", Ct)).StatusCode);

            // It can be read again: the phones get it with the same id.
            TestFiles.Png(Path.Combine(dir, "b.png"));
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"api/picture?id={next}", Ct)).StatusCode);
            Assert.Null(_server.OfferPicture(null));
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"api/picture?id={next}", Ct)).StatusCode);
            using var remote = Client(remote: true);
            Assert.Equal(HttpStatusCode.NotFound, (await remote.GetAsync($"api/picture?id={next}", Ct)).StatusCode);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task The_control_api_needs_the_token_and_runs_commands_with_text()
    {
        await _server.StartAsync(_port, _remotePort, null, controlToken: "0123456789abcdef0123456789abcdef");
        _server.Publish(new { title = "Psalm 42" });
        using var client = Client(header: false, remote: true);

        // Without a token, or with a wrong one: refused; five wrong tries lock the address out for a while.
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("api/v1/state", Ct)).StatusCode);
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "0123456789abcdef0123456789abcdef");
        var state = JsonElement.Parse(await client.GetStringAsync("api/v1/state", Ct));
        Assert.Equal("Psalm 42", state.GetProperty("state").GetProperty("title").GetString());
        var version = state.GetProperty("version").GetInt64();

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("api/v1/command", new { action = "section", text = "C" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("api/v1/command", new { action = "next-item" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("api/v1/command", new { action = "reboot" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("api/v1/command", new { action = "message", text = new string('x', RemoteServer.MaxCommandText + 1) }, Ct)).StatusCode);
        lock (_commands)
        {
            Assert.Equal([new RemoteCommand("section", -1, "C"), new RemoteCommand("next-item")], _commands);
        }

        // The state waits for a change, as for the phones.
        var waiting = client.GetStringAsync($"api/v1/state?v={version}", Ct);
        _server.Publish(new { title = "Psalm 43" });
        Assert.Contains("Psalm 43", await waiting, StringComparison.Ordinal);

        // A new token takes effect without a restart; turning it off hides the API.
        await _server.StartAsync(_port, _remotePort, null, controlToken: "fedcba9876543210fedcba9876543210");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("api/v1/state", Ct)).StatusCode);
        await _server.StartAsync(_port, _remotePort, null);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("api/v1/state", Ct)).StatusCode);

        await _server.StartAsync(_port, _remotePort, null, controlToken: "0123456789abcdef0123456789abcdef");
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "wrong");
        for (var i = 0; i < 3; i++) // Two wrong tries above, three here: five.
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("api/v1/state", Ct)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.GetAsync("api/v1/state", Ct)).StatusCode);

        // Only on the remote control's port.
        using var lyrics = Client(header: false);
        Assert.Equal(HttpStatusCode.NotFound, (await lyrics.GetAsync("api/v1/state", Ct)).StatusCode);
    }

    [Fact]
    public async Task Pages_are_served_with_their_texts_and_strict_headers()
    {
        await _server.StartAsync(_port, _remotePort, null);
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
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("other", Ct)).StatusCode);
        using var remote = Client(remote: true);
        Assert.Equal("text/javascript", (await remote.GetAsync("remote.js", Ct)).Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task The_remote_control_has_its_own_port_out_of_reach_of_the_lyrics_page()
    {
        await _server.StartAsync(_port, _remotePort, RemotePassword.Hash("pw"));
        Assert.Equal(_remotePort, _server.RemotePort);
        Assert.All(_server.RemoteAddresses, a => Assert.EndsWith($":{_remotePort}/remote", a, StringComparison.Ordinal));

        // The lyrics page's origin (where custom scripts run) has no sign-in, session or commands.
        using var lyrics = Client();
        Assert.Equal(HttpStatusCode.NotFound, (await Login(lyrics, "pw")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Command(lyrics, "next")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await lyrics.GetAsync("api/session", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await lyrics.GetAsync("remote.js", Ct)).StatusCode);

        // The old remote address on the lyrics port is sent on to the remote control's port.
        using var noRedirect = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = new Uri($"http://127.0.0.1:{_port}/") };
        var moved = await noRedirect.GetAsync("remote", Ct);
        Assert.Equal(HttpStatusCode.Redirect, moved.StatusCode);
        Assert.Equal($"http://127.0.0.1:{_remotePort}/remote", moved.Headers.Location?.ToString());

        // The remote control's port has no lyrics page; its root opens the remote.
        using var remoteNoRedirect = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = new Uri($"http://127.0.0.1:{_remotePort}/") };
        Assert.Equal("/remote", (await remoteNoRedirect.GetAsync("", Ct)).Headers.Location?.ToString());
        Assert.Equal(HttpStatusCode.NotFound, (await remoteNoRedirect.GetAsync("lyrics.js", Ct)).StatusCode);

        // Both on one port would be one origin again.
        await using var same = new RemoteServer(_ => Task.CompletedTask);
        await Assert.ThrowsAsync<ArgumentException>(() => same.StartAsync(_port, _port, null));
    }

    [Fact]
    public async Task Custom_html_goes_into_the_lyrics_page_with_a_looser_policy()
    {
        _server.LyricsCustomHtml = "<script src=\"https://stats.example/s.js\"></script>";
        await _server.StartAsync(_port, _remotePort, null);
        using var client = Client();
        var response = await client.GetAsync("", Ct);
        var html = await response.Content.ReadAsStringAsync(Ct);
        Assert.Contains("<script src=\"https://stats.example/s.js\"></script>\n</body>", html, StringComparison.Ordinal);
        Assert.Contains("script-src 'self' 'unsafe-inline' http: https:", response.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);

        // The stage view page has none of it and keeps the strict policy.
        var stage = await client.GetAsync("stage", Ct);
        var stageHtml = await stage.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("stats.example", stageHtml, StringComparison.Ordinal);
        Assert.Contains("<title>Stage view</title>", stageHtml, StringComparison.Ordinal);
        Assert.Equal("default-src 'self'; frame-ancestors 'none'; form-action 'self'", stage.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("text/javascript", (await client.GetAsync("stage.js", Ct)).Content.Headers.ContentType?.MediaType);

        // The remote control keeps the strict policy.
        var remote = await client.GetAsync("remote", Ct);
        Assert.DoesNotContain("stats.example", await remote.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal("default-src 'self'; frame-ancestors 'none'; form-action 'self'", remote.Headers.GetValues("Content-Security-Policy").Single());
    }

    [Fact]
    public async Task The_lyrics_page_loads_its_look_and_open_pages_are_told_when_it_changes()
    {
        _server.LyricsLookCss = LyricsPageLook.Css(new AppSettings());
        await _server.StartAsync(_port, _remotePort, null);
        using var client = Client();
        Assert.Contains("href=\"/lyrics-look.css\"", await client.GetStringAsync("", Ct), StringComparison.Ordinal);
        var look = await client.GetAsync("lyrics-look.css?v=3", Ct);
        Assert.Equal("text/css", look.Content.Headers.ContentType?.MediaType);
        Assert.Contains("--lyrics-bg: #101318;", await look.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await Client(remote: true).GetAsync("lyrics-look.css", Ct)).StatusCode);

        using var first = JsonDocument.Parse(await client.GetStringAsync("api/state", Ct));
        var version = first.RootElement.GetProperty("version").GetInt64();
        var lookVersion = first.RootElement.GetProperty("look").GetInt64();

        // A waiting page is woken by a new look, and the same look wakes nobody.
        var waiting = client.GetStringAsync($"api/state?v={version}", Ct);
        _server.LyricsLookCss = LyricsPageLook.Css(new AppSettings());
        await Task.Delay(150, Ct);
        Assert.False(waiting.IsCompleted);
        _server.LyricsLookCss = LyricsPageLook.Css(new AppSettings { LyricsPageBackgroundColor = "#FFFFFF" });
        using var second = JsonDocument.Parse(await waiting);
        Assert.Equal(lookVersion + 1, second.RootElement.GetProperty("look").GetInt64());
        Assert.Contains("--lyrics-bg: #FFFFFF;", await client.GetStringAsync("lyrics-look.css", Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_page_options_come_with_the_state_and_wake_open_pages()
    {
        _server.LyricsPageOptions = LyricsPageLook.PageJson(new AppSettings());
        await _server.StartAsync(_port, _remotePort, null);
        using var client = Client();
        using var first = JsonDocument.Parse(await client.GetStringAsync("api/state", Ct));
        Assert.True(first.RootElement.GetProperty("page").GetProperty("chords").GetBoolean());
        var version = first.RootElement.GetProperty("version").GetInt64();
        var look = first.RootElement.GetProperty("look").GetInt64();

        // The same options wake nobody; new ones do, without loading the look again.
        var waiting = client.GetStringAsync($"api/state?v={version}", Ct);
        _server.LyricsPageOptions = LyricsPageLook.PageJson(new AppSettings());
        await Task.Delay(150, Ct);
        Assert.False(waiting.IsCompleted);
        _server.LyricsPageOptions = LyricsPageLook.PageJson(new AppSettings { LyricsPageShowChords = false, LyricsPageIdleText = "Welcome" });
        using var second = JsonDocument.Parse(await waiting);
        Assert.False(second.RootElement.GetProperty("page").GetProperty("chords").GetBoolean());
        Assert.Equal("Welcome", second.RootElement.GetProperty("page").GetProperty("idle").GetString());
        Assert.Equal(look, second.RootElement.GetProperty("look").GetInt64());
    }

    [Fact]
    public async Task State_is_long_polled_until_it_changes()
    {
        await _server.StartAsync(_port, _remotePort, null);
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
        await _server.StartAsync(_port, _remotePort, hash);
        using var client = Client(remote: true);
        using var session = JsonDocument.Parse(await client.GetStringAsync("api/session", Ct));
        Assert.True(session.RootElement.GetProperty("passwordSet").GetBoolean());
        Assert.False(session.RootElement.GetProperty("signedIn").GetBoolean());

        Assert.Equal(HttpStatusCode.Forbidden, (await Command(client, "next")).StatusCode);

        // A form or link from another site cannot send the header.
        using var crossSite = Client(header: false, remote: true);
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
        using var forged = Client(remote: true);
        forged.DefaultRequestHeaders.Add("Cookie", RemoteServer.CookieName + "=made-up");
        Assert.Equal(HttpStatusCode.Forbidden, (await Command(forged, "next")).StatusCode);

        // Starting again with the same port and password (Options closed with OK) keeps everyone signed in.
        await _server.StartAsync(_port, _remotePort, hash);
        Assert.Equal(HttpStatusCode.NoContent, (await Command(client, "next")).StatusCode);

        // A new password restarts the server, which signs everyone out.
        await _server.StartAsync(_port, _remotePort, RemotePassword.Hash("open sesame"));
        Assert.Equal(HttpStatusCode.Forbidden, (await Command(client, "next")).StatusCode);
    }

    [Fact]
    public async Task Without_a_password_nobody_can_sign_in()
    {
        await _server.StartAsync(_port, _remotePort, null);
        using var client = Client(remote: true);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(client, string.Empty)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Command(client, "next")).StatusCode);
    }

    [Fact]
    public async Task Too_many_wrong_passwords_lock_the_address_out()
    {
        await _server.StartAsync(_port, _remotePort, RemotePassword.Hash("right"));
        using var client = Client(remote: true);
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
        await _server.StartAsync(_port, _remotePort, null);
        await using var second = new RemoteServer(_ => Task.CompletedTask);
        await Assert.ThrowsAnyAsync<IOException>(() => second.StartAsync(_port, _remotePort, null));
        Assert.False(second.IsRunning);
        Assert.Empty(second.Addresses);

        await _server.StopAsync();
        await _server.StopAsync();
        Assert.False(_server.IsRunning);
    }

    [Fact]
    public async Task The_remote_control_can_be_served_over_https_with_its_own_certificate()
    {
        var dir = Directory.CreateTempSubdirectory("cantibeam-https-").FullName;
        try
        {
            using var certificate = RemoteCertificate.LoadOrCreate(Path.Combine(dir, "cert"));
            await _server.StartAsync(_port, _remotePort, RemotePassword.Hash("pw"), certificate);
            Assert.Same(certificate, _server.Certificate);
            Assert.All(_server.RemoteAddresses, a => Assert.StartsWith("https://", a, StringComparison.Ordinal));

            // A phone that accepted the certificate signs in; the session cookie is only sent over HTTPS.
            string? seen = null;
            var handler = new HttpClientHandler
            {
                CookieContainer = new CookieContainer(),
                ServerCertificateCustomValidationCallback = (_, cert, _, _) =>
                {
                    seen = cert?.Thumbprint;
                    return true;
                },
            };
            using var phone = new HttpClient(handler) { BaseAddress = new Uri($"https://127.0.0.1:{_remotePort}/") };
            phone.DefaultRequestHeaders.Add("X-Cantibeam", "1");
            var login = await Login(phone, "pw");
            Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
            Assert.Equal(certificate.Thumbprint, seen);
            Assert.Contains("secure", login.Headers.GetValues("Set-Cookie").Single(), StringComparison.OrdinalIgnoreCase);
            Assert.Equal(HttpStatusCode.NoContent, (await Command(phone, "next")).StatusCode);

            // Plain HTTP on the remote port gets no answer; the lyrics page stays plain HTTP.
            using var plain = Client(remote: true);
            await Assert.ThrowsAnyAsync<HttpRequestException>(() => plain.GetAsync("remote", Ct));
            using var lyrics = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = new Uri($"http://127.0.0.1:{_port}/") };
            Assert.Equal(HttpStatusCode.OK, (await lyrics.GetAsync("", Ct)).StatusCode);
            Assert.Equal($"https://127.0.0.1:{_remotePort}/remote", (await lyrics.GetAsync("remote", Ct)).Headers.Location?.ToString());

            // Turned off in Options: the remote control is served over plain HTTP again.
            await _server.StartAsync(_port, _remotePort, null);
            Assert.Null(_server.Certificate);
            Assert.All(_server.RemoteAddresses, a => Assert.StartsWith("http://", a, StringComparison.Ordinal));
        }
        finally
        {
            await _server.StopAsync();
            Directory.Delete(dir, recursive: true);
        }
    }
}
