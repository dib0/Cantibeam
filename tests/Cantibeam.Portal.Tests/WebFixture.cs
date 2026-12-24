using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Cantibeam.Portal.Services.Mail;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Cantibeam.Portal.Tests;

/// <summary>
/// A clock that runs like the real one but can be set ahead, for tests of a whole portal: timers keep running (a
/// frozen clock would stop the server's own waits), while sign-in codes and sessions see the time move.
/// </summary>
public sealed class ShiftedClock : TimeProvider
{
    private long _offsetTicks;

    public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + TimeSpan.FromTicks(Interlocked.Read(ref _offsetTicks));

    /// <summary>Sets the clock ahead by <paramref name="time"/>.</summary>
    public void Advance(TimeSpan time) => Interlocked.Add(ref _offsetTicks, time.Ticks);
}

/// <summary>
/// The whole portal on a test server with a fresh data directory, and a browser-like client that keeps cookies
/// and does not follow redirects (so tests see where they go). One per test.
/// </summary>
public sealed partial class WebFixture : IAsyncDisposable
{
    public const string Password = "correct horse battery";

    private readonly WebApplication _app;
    private readonly CookieContainer _cookies = new();

    private WebFixture(string dataDirectory, WebApplication app)
    {
        DataDirectory = dataDirectory;
        _app = app;
        Client = new HttpClient(new CookieHandler(_cookies) { InnerHandler = app.GetTestServer().CreateHandler() })
        {
            BaseAddress = new Uri("http://localhost/"),
        };
    }

    public string DataDirectory { get; }

    public HttpClient Client { get; }

    public FakeMail Mail => (FakeMail)_app.Services.GetRequiredService<IMailSender>();

    public IServiceProvider Services => _app.Services;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// Starts a portal; <paramref name="settings"/> adds or overrides configuration values, and
    /// <paramref name="clock"/> replaces the clock (for tests that need time to pass).
    /// </summary>
    public static async Task<WebFixture> CreateAsync(bool registration = true, IDictionary<string, string?>? settings = null, TimeProvider? clock = null)
    {
        var dir = Directory.CreateTempSubdirectory("cantibeam-portal-web-").FullName;
        var app = await PortalApp.BuildAsync(["--environment=Testing"], builder =>
        {
            builder.WebHost.UseTestServer();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Portal:DataDirectory"] = dir,
                ["Portal:RegistrationEnabled"] = registration ? "true" : "false",
                ["Portal:MaxUploadMegabytes"] = "1",
            });
            if (settings is not null)
            {
                builder.Configuration.AddInMemoryCollection(settings);
            }
        }, services =>
        {
            if (clock is not null)
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton(clock);
            }

            services.RemoveAll<IMailSender>();
            services.AddSingleton<IMailSender, FakeMail>();
            // Cheap hashing keeps the tests fast; the real parameters are tested on their own.
            services.RemoveAll<Microsoft.AspNetCore.Identity.IPasswordHasher<Data.Entities.PortalUser>>();
            services.AddSingleton<Microsoft.AspNetCore.Identity.IPasswordHasher<Data.Entities.PortalUser>>(
                new Services.Security.Argon2PasswordHasher(new Services.Security.Argon2Parameters(64, 1, 1)));
        });
        await app.StartAsync(Ct);
        return new WebFixture(dir, app);
    }

    /// <summary>The cookies of <see cref="Client"/>.</summary>
    public CookieContainer Cookies => _cookies;

    /// <summary>Same portal, a second browser: with its own cookies, or with the given ones (a browser that was used elsewhere).</summary>
    public HttpClient NewBrowser(CookieContainer? cookies = null) =>
        new(new CookieHandler(cookies ?? new CookieContainer()) { InnerHandler = _app.GetTestServer().CreateHandler() }) { BaseAddress = new Uri("http://localhost/") };

    public async Task<(HttpStatusCode Status, string Html)> GetAsync(string path, HttpClient? client = null)
    {
        using var response = await (client ?? Client).GetAsync(new Uri(path, UriKind.Relative), Ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>The anti-forgery token on <paramref name="path"/> (every signed-in page has one, for signing out).</summary>
    public async Task<string> TokenAsync(string path = "/", HttpClient? client = null)
    {
        var (_, html) = await GetAsync(path, client);
        var token = TokenPattern().Match(html);
        Assert.True(token.Success, "No anti-forgery token on " + path);
        return WebUtility.HtmlDecode(token.Groups[1].Value);
    }

    /// <summary>
    /// Fills in a server-rendered form as a browser would: reads the page for its anti-forgery token, then posts
    /// the fields with the form's name. Returns the answer (redirects not followed).
    /// </summary>
    public async Task<HttpResponseMessage> PostFormAsync(string path, string formName, IDictionary<string, string> fields, HttpClient? client = null)
    {
        client ??= Client;
        var (_, html) = await GetAsync(path, client);
        var token = TokenPattern().Match(html);
        Assert.True(token.Success, "No anti-forgery token on " + path);
        var values = new Dictionary<string, string>(fields)
        {
            ["_handler"] = formName,
            ["__RequestVerificationToken"] = WebUtility.HtmlDecode(token.Groups[1].Value),
        };
        using var content = new FormUrlEncodedContent(values);
        return await client.PostAsync(new Uri(path, UriKind.Relative), content, Ct);
    }

    /// <summary>
    /// Registers an organisation with its owner, confirms the address through the mailed link and signs in on
    /// <paramref name="client"/> (or <see cref="Client"/>), as a person would.
    /// </summary>
    public async Task RegisterAsync(string email = "olivia@example.org", HttpClient? client = null)
    {
        await RegisterUnconfirmedAsync(email, client);
        var (status, html) = await GetAsync(ConfirmationLink(email), client);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("Your e-mail address is confirmed", html, StringComparison.Ordinal);
        using var signIn = await SignInAsync(email, Password, client);
        Assert.Equal(HttpStatusCode.Redirect, signIn.StatusCode);
    }

    /// <summary>Posts the registration form; the owner gets a confirmation mail and is not signed in.</summary>
    public async Task<string> RegisterUnconfirmedAsync(string email = "olivia@example.org", HttpClient? client = null)
    {
        using var response = await PostFormAsync("/account/register", "register", new Dictionary<string, string>
        {
            ["Input.Organisation"] = "St. Example",
            ["Input.Name"] = "Olivia Owner",
            ["Input.Email"] = email,
            ["Input.Password"] = Password,
            ["Input.Language"] = "en",
        }, client);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync(Ct);
    }

    /// <summary>The local path and query of the last confirmation link mailed to <paramref name="email"/>.</summary>
    public string ConfirmationLink(string email) =>
        Mail.Sent.Last(m => m.To == email && m.Link?.AbsolutePath == "/account/confirm-email").Link!.PathAndQuery;

    public async Task<HttpResponseMessage> SignInAsync(string email, string password, HttpClient? client = null) =>
        await PostFormAsync("/account/login", "login", new Dictionary<string, string>
        {
            ["Input.Email"] = email,
            ["Input.Password"] = password,
        }, client);

    /// <summary>The code of an authenticator app for <paramref name="base32Key"/> now, or at <paramref name="at"/> (RFC 6238).</summary>
    public static string Totp(string base32Key, DateTimeOffset? at = null)
    {
        var key = Base32(base32Key);
        var counter = (at ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds() / 30;
        var bytes = BitConverter.GetBytes(counter);
        if (BitConverter.IsLittleEndian)
        {
            Array.Reverse(bytes);
        }

#pragma warning disable CA5350 // TOTP is defined on HMAC-SHA1.
        var hash = HMACSHA1.HashData(key, bytes);
#pragma warning restore CA5350
        var offset = hash[^1] & 0x0f;
        var code = ((hash[offset] & 0x7f) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (code % 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }

    private static byte[] Base32(string text)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bits = 0;
        var value = 0;
        var output = new List<byte>();
        foreach (var c in text.ToUpperInvariant().Replace(" ", string.Empty, StringComparison.Ordinal).TrimEnd('='))
        {
            value = (value << 5) | alphabet.IndexOf(c, StringComparison.Ordinal);
            bits += 5;
            if (bits >= 8)
            {
                output.Add((byte)(value >> (bits - 8)));
                bits -= 8;
            }
        }

        return [.. output];
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(DataDirectory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\" (?:type=\"hidden\" )?value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    /// <summary>Keeps cookies between requests, like a browser.</summary>
    private sealed class CookieHandler(CookieContainer cookies) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!.IsAbsoluteUri ? request.RequestUri : new Uri(new Uri("http://localhost/"), request.RequestUri);
            var header = cookies.GetCookieHeader(uri);
            if (header.Length > 0)
            {
                request.Headers.Add("Cookie", header);
            }

            var response = await base.SendAsync(request, cancellationToken);
            if (response.Headers.TryGetValues("Set-Cookie", out var values))
            {
                foreach (var value in values)
                {
                    cookies.SetCookies(uri, value);
                }
            }

            return response;
        }
    }

    /// <summary>A bearer token header for the sync API.</summary>
    public static AuthenticationHeaderValue Bearer(string token) => new("Bearer", token);
}
