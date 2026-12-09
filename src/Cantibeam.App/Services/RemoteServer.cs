using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cantibeam.Core.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Cantibeam.App.Services;

/// <summary>What a remote client asks the program to do.</summary>
public sealed record RemoteCommand(string Action, int Index = -1);

/// <summary>
/// Serves the lyrics page (anyone on the network, read-only) and the remote control (password)
/// over plain HTTP on the local network. Pages ask for <c>/api/state</c>, which waits until the
/// live state changes (long polling), so they update straight away without a constant stream.
/// </summary>
public sealed partial class RemoteServer : IAsyncDisposable
{
    public const string CookieName = "cantibeam_remote";
    private const string RequiredHeader = "X-Cantibeam";
    private static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(12);
    private static readonly TimeSpan PollTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan LockoutWindow = TimeSpan.FromMinutes(5);
    private const int MaxFailedLogins = 5;

    private readonly Func<RemoteCommand, Task> _execute;
    private readonly ConcurrentDictionary<string, DateTime> _sessions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<IPAddress, (int Count, DateTime Since)> _failures = new();
    private readonly Lock _stateGate = new();
    private WebApplication? _app;
    private string? _passwordHash;
    private string _state = "{}";
    private long _version = 1;
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public RemoteServer(Func<RemoteCommand, Task> execute) => _execute = execute;

    public bool IsRunning => _app is not null;

    public int Port { get; private set; }

    /// <summary>HTML added before the end of the lyrics page body (statistics, notices); null adds nothing.</summary>
    public string? LyricsCustomHtml { get; set; }

    // With custom HTML the lyrics page may run inline scripts and load from other sites (for statistics
    // services); it still cannot be framed. The remote control page keeps the strict policy.
    private const string CustomContentPolicy =
        "default-src 'self' http: https:; script-src 'self' 'unsafe-inline' http: https:; style-src 'self' 'unsafe-inline' http: https:; " +
        "img-src 'self' data: http: https:; font-src 'self' data: http: https:; frame-ancestors 'none'; form-action 'self'";

    /// <summary>Addresses other devices on the network can open.</summary>
    public IReadOnlyList<string> Addresses => IsRunning ? LocalAddresses().Select(ip => $"http://{ip}:{Port}/").ToList() : [];

    /// <summary>
    /// Starts the server, or restarts it when the port or password changed; throws
    /// <see cref="IOException"/> when the port is in use.
    /// </summary>
    public async Task StartAsync(int port, string? passwordHash)
    {
        // Same port and password: keep running, so phones stay logged in and pages keep their connection.
        if (IsRunning && Port == port && string.Equals(_passwordHash, passwordHash, StringComparison.Ordinal))
        {
            return;
        }

        await StopAsync();
        _passwordHash = passwordHash;
        _sessions.Clear();

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = 4096;
            options.Limits.MaxRequestHeadersTotalSize = 16 * 1024;
            options.ListenAnyIP(port);
        });

        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            var headers = context.Response.Headers;
            headers.XContentTypeOptions = "nosniff";
            headers.CacheControl = "no-store";
            headers["Referrer-Policy"] = "no-referrer";
            headers.ContentSecurityPolicy = "default-src 'self'; frame-ancestors 'none'; form-action 'self'";
            await next(context);
        });
        MapRoutes(app);

        await app.StartAsync();
        _app = app;
        Port = port;
    }

    public async Task StopAsync()
    {
        if (_app is { } app)
        {
            _app = null;
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync();

    /// <summary>Publishes the live state (JSON); waiting pages get it when it differs from the last one.</summary>
    public void Publish(object state)
    {
        var json = JsonSerializer.Serialize(state, JsonSerializerOptions.Web);
        TaskCompletionSource changed;
        lock (_stateGate)
        {
            if (json == _state)
            {
                return;
            }

            _state = json;
            _version++;
            changed = _changed;
            _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        changed.TrySetResult();
    }

    private void MapRoutes(WebApplication app)
    {
        app.MapGet("/", (HttpContext context) =>
        {
            var custom = LyricsCustomHtml;
            if (string.IsNullOrWhiteSpace(custom))
            {
                return Page("lyrics.html");
            }

            context.Response.Headers.ContentSecurityPolicy = CustomContentPolicy;
            return Page("lyrics.html", custom);
        });
        app.MapGet("/remote", () => Page("remote.html"));
        app.MapGet("/style.css", () => Page("style.css"));
        app.MapGet("/lyrics.js", () => Page("lyrics.js"));
        app.MapGet("/remote.js", () => Page("remote.js"));

        app.MapGet("/api/state", async (HttpContext context, long? v) =>
        {
            Task wait;
            lock (_stateGate)
            {
                wait = _changed.Task;
                if (v != _version)
                {
                    return Results.Content($"{{\"version\":{_version},\"state\":{_state}}}", "application/json");
                }
            }

            await Task.WhenAny(wait, Task.Delay(PollTimeout, context.RequestAborted));
            lock (_stateGate)
            {
                return Results.Content($"{{\"version\":{_version},\"state\":{_state}}}", "application/json");
            }
        });

        app.MapGet("/api/session", (HttpContext context) => Results.Json(new
        {
            passwordSet = _passwordHash is not null,
            signedIn = IsSignedIn(context),
        }));

        app.MapPost("/api/login", async (HttpContext context) =>
        {
            if (!HasRequiredHeader(context))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            var ip = context.Connection.RemoteIpAddress ?? IPAddress.None;
            if (IsLockedOut(ip))
            {
                return Results.Json(new { error = Loc.T("Too many wrong passwords. Try again in a few minutes.") }, statusCode: StatusCodes.Status429TooManyRequests);
            }

            LoginRequest? request;
            try
            {
                request = await context.Request.ReadFromJsonAsync<LoginRequest>(context.RequestAborted);
            }
            catch (JsonException)
            {
                return Results.BadRequest();
            }

            if (!RemotePassword.Verify(request?.Password, _passwordHash))
            {
                RecordFailure(ip);
                await Task.Delay(500, context.RequestAborted);
                return Results.Json(new { error = Loc.T("Wrong password.") }, statusCode: StatusCodes.Status401Unauthorized);
            }

            _failures.TryRemove(ip, out _);
            var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
            _sessions[token] = DateTime.UtcNow + SessionLifetime;
            context.Response.Cookies.Append(CookieName, token, new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Strict,
                Path = "/",
                MaxAge = SessionLifetime,
            });
            return Results.NoContent();
        });

        app.MapPost("/api/command", async (HttpContext context) =>
        {
            if (!HasRequiredHeader(context) || !IsSignedIn(context))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            RemoteCommand? command;
            try
            {
                command = await context.Request.ReadFromJsonAsync<RemoteCommand>(context.RequestAborted);
            }
            catch (JsonException)
            {
                return Results.BadRequest();
            }

            if (command is null || !KnownActions.Contains(command.Action))
            {
                return Results.BadRequest();
            }

            await _execute(command);
            return Results.NoContent();
        });
    }

    private static readonly HashSet<string> KnownActions = ["next", "previous", "black", "hide", "logo", "clear", "slide", "item"];

    private sealed record LoginRequest(string? Password);

    // A header a plain form or link from another site cannot send: blocks cross-site requests.
    private static bool HasRequiredHeader(HttpContext context) => context.Request.Headers[RequiredHeader] == "1";

    private bool IsSignedIn(HttpContext context)
    {
        if (_passwordHash is null || !context.Request.Cookies.TryGetValue(CookieName, out var token) || token is null)
        {
            return false;
        }

        if (_sessions.TryGetValue(token, out var expires) && expires > DateTime.UtcNow)
        {
            return true;
        }

        _sessions.TryRemove(token, out _);
        return false;
    }

    private bool IsLockedOut(IPAddress ip) =>
        _failures.TryGetValue(ip, out var f) && f.Count >= MaxFailedLogins && DateTime.UtcNow - f.Since < LockoutWindow;

    private void RecordFailure(IPAddress ip) =>
        _failures.AddOrUpdate(ip, _ => (1, DateTime.UtcNow), (_, f) => DateTime.UtcNow - f.Since > LockoutWindow ? (1, DateTime.UtcNow) : (f.Count + 1, f.Since));

    private static IResult Page(string name, string? customHtml = null)
    {
        var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Cantibeam.App.Remote." + name);
        if (stream is null)
        {
            return Results.NotFound();
        }

        if (name.EndsWith(".html", StringComparison.Ordinal))
        {
            using var reader = new StreamReader(stream);
            var html = PageTextRegex().Replace(reader.ReadToEnd(), m => WebUtility.HtmlEncode(m.Groups[1].Value == "lang" ? Loc.Current : Loc.T(m.Groups[1].Value)));
            if (customHtml is not null)
            {
                // Inserted after the [[text]] replacement, so the church's own HTML is left exactly as written.
                var end = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
                html = end < 0 ? html + customHtml : html.Insert(end, customHtml + "\n");
            }

            return Results.Content(html, "text/html; charset=utf-8");
        }

        var type = Path.GetExtension(name) switch
        {
            ".html" => "text/html; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            _ => "text/javascript; charset=utf-8",
        };
        return Results.Stream(stream, type);
    }

    /// <summary>A [[text]] marker in a page: replaced by the translated, HTML-encoded text ([[lang]] by the language code).</summary>
    [GeneratedRegex(@"\[\[([^\[\]]+)\]\]")]
    private static partial Regex PageTextRegex();

    private static List<IPAddress> LocalAddresses()
    {
        var found = new List<IPAddress>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                found.AddRange(nic.GetIPProperties().UnicastAddresses
                    .Select(a => a.Address)
                    .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a) && !a.ToString().StartsWith("169.254.", StringComparison.Ordinal)));
            }
        }
        catch (NetworkInformationException)
        {
        }

        return found.Count > 0 ? found : [IPAddress.Loopback];
    }
}
