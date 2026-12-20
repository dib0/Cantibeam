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

/// <summary>What a remote client asks the program to do: an action, with a number or text for some.</summary>
public sealed record RemoteCommand(string Action, int Index = -1, string? Text = null);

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
    private string? _controlToken;
    private Mcp.BearerToken? _control;
    private string _state = "{}";
    private long _version = 1;
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public RemoteServer(Func<RemoteCommand, Task> execute) => _execute = execute;

    public bool IsRunning => _app is not null;

    public int Port { get; private set; }

    /// <summary>HTML added before the end of the lyrics page body (statistics, notices); null adds nothing.</summary>
    public string? LyricsCustomHtml { get; set; }

    private string _lyricsLook = string.Empty;
    private long _lookVersion = 1;

    /// <summary>
    /// The lyrics page's font and colours (<see cref="Core.Settings.LyricsPageLook.Css"/>). Open pages are woken when
    /// it changes and load it again, so a change in Options shows on the phones at once.
    /// </summary>
    public string LyricsLookCss
    {
        get => _lyricsLook;
        set => SetPageSetting(ref _lyricsLook, value ?? string.Empty, newLook: true);
    }

    private string _lyricsPageOptions = "{}";

    /// <summary>
    /// What the lyrics page shows besides the slide (<see cref="Core.Settings.LyricsPageLook.PageJson"/>): sent with
    /// every state, and open pages are woken when it changes.
    /// </summary>
    public string LyricsPageOptions
    {
        get => _lyricsPageOptions;
        set => SetPageSetting(ref _lyricsPageOptions, string.IsNullOrWhiteSpace(value) ? "{}" : value, newLook: false);
    }

    private void SetPageSetting(ref string field, string value, bool newLook)
    {
        TaskCompletionSource changed;
        lock (_stateGate)
        {
            if (string.Equals(value, field, StringComparison.Ordinal))
            {
                return;
            }

            field = value;
            if (newLook)
            {
                _lookVersion++;
            }

            _version++;
            changed = _changed;
            _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        changed.TrySetResult();
    }

    // With custom HTML the lyrics page may run inline scripts and load from other sites (for statistics
    // services); it still cannot be framed. The remote control page keeps the strict policy.
    private const string CustomContentPolicy =
        "default-src 'self' http: https:; script-src 'self' 'unsafe-inline' http: https:; style-src 'self' 'unsafe-inline' http: https:; " +
        "img-src 'self' data: http: https:; font-src 'self' data: http: https:; frame-ancestors 'none'; form-action 'self'";

    /// <summary>Addresses other devices on the network can open.</summary>
    public IReadOnlyList<string> Addresses => IsRunning ? LocalAddresses().Select(ip => $"http://{ip}:{Port}/").ToList() : [];

    /// <summary>The remote control's own port: another origin than the lyrics page.</summary>
    public int RemotePort { get; private set; }

    /// <summary>Addresses of the remote control.</summary>
    public IReadOnlyList<string> RemoteAddresses => IsRunning ? LocalAddresses().Select(ip => $"{RemoteScheme}://{ip}:{RemotePort}/remote").ToList() : [];

    /// <summary>The certificate the remote control is served with; null serves it over plain HTTP.</summary>
    public System.Security.Cryptography.X509Certificates.X509Certificate2? Certificate { get; private set; }

    private string RemoteScheme => Certificate is null ? "http" : "https";

    // What each port serves. The lyrics page may carry the church's own scripts (custom HTML), so the remote
    // control and its sign-in live on another port: another web origin, which those scripts cannot reach.
    private static readonly HashSet<string> LyricsPaths = ["/", "/stage", "/style.css", "/lyrics-look.css", "/lyrics.js", "/stage.js", "/api/state", "/api/picture", "/ask", "/ask.js", "/api/ask"];
    private static readonly HashSet<string> RemotePaths = ["/remote", "/style.css", "/remote.js", "/api/state", "/api/session", "/api/login", "/api/command", "/api/v1/state", "/api/v1/command", "/api/v1/schedule"];

    /// <summary>
    /// Starts the server, or restarts it when a port or the password changed; throws
    /// <see cref="IOException"/> when a port is in use.
    /// </summary>
    /// <param name="certificate">Serves the remote control over HTTPS with this certificate; null for plain HTTP.</param>
    /// <param name="controlToken">The token for the control API (Stream Deck, Companion); null turns it off.</param>
    public async Task StartAsync(int port, int remotePort, string? passwordHash, System.Security.Cryptography.X509Certificates.X509Certificate2? certificate = null, string? controlToken = null)
    {
        if (port == remotePort)
        {
            throw new ArgumentException("The lyrics page and the remote control need different ports.", nameof(remotePort));
        }

        // Same ports and password: keep running, so phones stay logged in and pages keep their connection.
        if (IsRunning && Port == port && RemotePort == remotePort && string.Equals(_passwordHash, passwordHash, StringComparison.Ordinal)
            && string.Equals(Certificate?.Thumbprint, certificate?.Thumbprint, StringComparison.Ordinal))
        {
            // A new or removed control token takes effect without restarting.
            SetControlToken(controlToken);
            return;
        }

        await StopAsync();
        _passwordHash = passwordHash;
        SetControlToken(controlToken);
        _sessions.Clear();

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = 4096;
            options.Limits.MaxRequestHeadersTotalSize = 16 * 1024;
            options.ListenAnyIP(port);
            if (certificate is null)
            {
                options.ListenAnyIP(remotePort);
            }
            else
            {
                options.ListenAnyIP(remotePort, listen => listen.UseHttps(certificate));
            }
        });

        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            // Each port serves only its own pages; the remote's old address on the lyrics port is sent on.
            var path = context.Request.Path.Value ?? "/";
            var onRemote = context.Connection.LocalPort == remotePort;
            if (!onRemote && path == "/remote")
            {
                context.Response.Redirect($"{(certificate is null ? "http" : "https")}://{context.Request.Host.Host}:{remotePort}/remote");
                return;
            }

            if (onRemote && path == "/")
            {
                context.Response.Redirect("/remote");
                return;
            }

            if (!(onRemote ? RemotePaths : LyricsPaths).Contains(path))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }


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
        RemotePort = remotePort;
        Certificate = certificate;
    }

    private void SetControlToken(string? token)
    {
        if (!string.Equals(token, _controlToken, StringComparison.Ordinal))
        {
            _controlToken = token;
            _control = string.IsNullOrEmpty(token) ? null : new Mcp.BearerToken(token);
        }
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

    // When the program last said it is alive (Environment.TickCount64), and whether it is closing.
    private long _lastBeat = Environment.TickCount64;
    private bool _closing;

    /// <summary>
    /// Says the program is alive: called from the UI thread a few times a second. A standby computer reads how long
    /// ago that was ("quiet" in the control API's state) to tell a frozen program from a quiet service.
    /// </summary>
    public void Beat() => Interlocked.Exchange(ref _lastBeat, Environment.TickCount64);

    /// <summary>Milliseconds since the last <see cref="Beat"/>.</summary>
    public long QuietMilliseconds => Environment.TickCount64 - Interlocked.Read(ref _lastBeat);

    /// <summary>
    /// Tells waiting clients the program is closing on purpose (the service is over), so a standby computer does not
    /// take over the screen.
    /// </summary>
    public void Closing()
    {
        TaskCompletionSource changed;
        lock (_stateGate)
        {
            if (_closing)
            {
                return;
            }

            _closing = true;
            _version++;
            changed = _changed;
            _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        changed.TrySetResult();
    }

    /// <summary>
    /// Writes the schedule as a schedule file, media included, for a standby computer (<c>/api/v1/schedule</c>); null
    /// answers 404.
    /// </summary>
    public Func<Stream, CancellationToken, Task>? ScheduleWriter { get; set; }

    /// <summary>The longest a control API client may ask the state request to wait (<c>wait</c>, in seconds).</summary>
    public static int MaxWaitSeconds => (int)PollTimeout.TotalSeconds;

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

    /// <summary>The longest side of a picture on the phones.</summary>
    private const int PictureSize = 1280;

    /// <summary>The live picture: its file, the id the pages ask for it with, and its small version, made once for all phones.</summary>
    private sealed record LivePicture(string Path, string Id, Lazy<Task<byte[]?>> Jpeg);

    private volatile LivePicture? _picture;

    /// <summary>
    /// Offers the picture that is live now to the lyrics page, or none. Returns the id for the state. Only this one can
    /// be fetched, and only by its id: a page never names a file.
    /// </summary>
    public string? OfferPicture(string? path)
    {
        if (!string.Equals(path, _picture?.Path, StringComparison.Ordinal))
        {
            _picture = path is null ? null : new LivePicture(path, Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)), Read(path));
        }

        return _picture?.Id;
    }

    // Read once for all phones, when the first one asks.
    private static Lazy<Task<byte[]?>> Read(string path) => new(() => Task.Run(() =>
    {
        try
        {
            return File.Exists(path) ? ImageCache.ToJpeg(path, PictureSize) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }));

    private async Task<IResult> PictureAsync(string? id)
    {
        if (_picture is not { } picture || picture.Id != id)
        {
            return Results.NotFound();
        }

        if (await picture.Jpeg.Value is { } jpeg)
        {
            return Results.Bytes(jpeg, "image/jpeg");
        }

        // A network folder can be away for a moment: read it again when a phone asks again.
        Interlocked.CompareExchange(ref _picture, picture with { Jpeg = Read(picture.Path) }, picture);
        return Results.NotFound();
    }

    private void MapRoutes(WebApplication app)
    {
        app.MapGet("/api/picture", (string? id) => PictureAsync(id));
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
        // The stage view for musicians' phones: never with the church's custom HTML.
        app.MapGet("/stage", () => Page("stage.html"));
        app.MapGet("/stage.js", () => Page("stage.js"));
        // Questions from the congregation: like the stage view never with custom HTML.
        app.MapGet("/ask", () => Page("ask.html"));
        app.MapGet("/ask.js", () => Page("ask.js"));
        app.MapGet("/api/ask", () => Results.Json(new { open = Questions?.IsOpen == true }));
        app.MapPost("/api/ask", (Delegate)AskAsync);
        app.MapGet("/remote", () => Page("remote.html"));
        app.MapGet("/style.css", () => Page("style.css"));
        app.MapGet("/lyrics.js", () => Page("lyrics.js"));
        app.MapGet("/lyrics-look.css", () => Results.Content(LyricsLookCss, "text/css; charset=utf-8"));
        app.MapGet("/remote.js", () => Page("remote.js"));

        app.MapGet("/api/state", async (HttpContext context, long? v) =>
        {
            Task wait;
            lock (_stateGate)
            {
                wait = _changed.Task;
                if (v != _version)
                {
                    return StateJson();
                }
            }

            await Task.WhenAny(wait, Task.Delay(PollTimeout, context.RequestAborted));
            lock (_stateGate)
            {
                return StateJson();
            }
        });

        // The control API: the same state and commands as the remote control, for tools that send a token instead
        // of signing in (a Stream Deck plugin, Bitfocus Companion). A token cannot be sent by another web page, so
        // it needs no extra header.
        app.MapGet("/api/v1/state", async (HttpContext context, long? v, int? wait) =>
        {
            if (CheckControlToken(context) is { } refused)
            {
                return refused;
            }

            Task changed;
            lock (_stateGate)
            {
                changed = _changed.Task;
                if (v != _version)
                {
                    return StateJson();
                }
            }

            // A standby computer asks often (wait=2): it must notice within seconds when this program stops.
            var timeout = wait is { } seconds ? TimeSpan.FromSeconds(Math.Clamp(seconds, 1, MaxWaitSeconds)) : PollTimeout;
            await Task.WhenAny(changed, Task.Delay(timeout, context.RequestAborted));
            lock (_stateGate)
            {
                return StateJson();
            }
        });

        app.MapGet("/api/v1/schedule", async (HttpContext context) =>
        {
            if (CheckControlToken(context) is { } refused)
            {
                await refused.ExecuteAsync(context);
                return;
            }

            if (ScheduleWriter is not { } writer)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            context.Response.ContentType = "application/zip";
            await writer(context.Response.Body, context.RequestAborted);
        });

        app.MapPost("/api/v1/command", async (HttpContext context) =>
        {
            if (CheckControlToken(context) is { } refused)
            {
                return refused;
            }

            return await RunCommandAsync(context);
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
                Secure = context.Request.IsHttps,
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

            return await RunCommandAsync(context);
        });
    }

    /// <summary>Takes the questions from the phones; null takes none.</summary>
    public QuestionBoard? Questions { get; set; }

    private sealed record AskRequest(string? Text, string? Name);

    private async Task<IResult> AskAsync(HttpContext context)
    {
        if (!HasRequiredHeader(context))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        AskRequest? request;
        try
        {
            request = await context.Request.ReadFromJsonAsync<AskRequest>(context.RequestAborted);
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }

        var result = Questions?.Ask(request?.Text, request?.Name, context.Connection.RemoteIpAddress ?? IPAddress.None, DateTime.Now) ?? AskResult.Closed;
        return result switch
        {
            AskResult.Received => Results.NoContent(),
            AskResult.Closed => Results.Json(new { error = Loc.T("Questions are closed at the moment.") }, statusCode: StatusCodes.Status409Conflict),
            AskResult.TooFast => Results.Json(new { error = Loc.T("Please wait a moment before you send another question.") }, statusCode: StatusCodes.Status429TooManyRequests),
            _ => Results.Json(new { error = Loc.T("Type your question first.") }, statusCode: StatusCodes.Status400BadRequest),
        };
    }

    private async Task<IResult> RunCommandAsync(HttpContext context)
    {
        RemoteCommand? command;
        try
        {
            command = await context.Request.ReadFromJsonAsync<RemoteCommand>(context.RequestAborted);
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }

        if (command is null || !KnownActions.Contains(command.Action) || command.Text?.Length > MaxCommandText)
        {
            return Results.BadRequest();
        }

        await _execute(command);
        return Results.NoContent();
    }

    /// <summary>The longest text a command may carry (a stage message, a section key).</summary>
    public const int MaxCommandText = 200;

    /// <summary>Null when the request carries the control token; otherwise the answer to give.</summary>
    private IResult? CheckControlToken(HttpContext context)
    {
        if (_control is not { } control)
        {
            return Results.NotFound();
        }

        var ip = context.Connection.RemoteIpAddress ?? IPAddress.None;
        if (IsLockedOut(ip))
        {
            return Results.StatusCode(StatusCodes.Status429TooManyRequests);
        }

        if (!control.Accepts(context.Request.Headers.Authorization))
        {
            RecordFailure(ip);
            return Results.StatusCode(StatusCodes.Status401Unauthorized);
        }

        return null;
    }

    // Called with _stateGate held. "look" tells the lyrics page to load its font and colours again; "page" says
    // whether it shows the title and the Chords check box, and its text for when nothing is live.
    // "quiet" is how long ago the program last said it is alive, "closing" whether it is closing on purpose.
    private IResult StateJson() =>
        Results.Content($"{{\"version\":{_version},\"look\":{_lookVersion},\"quiet\":{QuietMilliseconds},\"closing\":{(_closing ? "true" : "false")},\"page\":{_lyricsPageOptions},\"state\":{_state}}}", "application/json");

    private static readonly HashSet<string> KnownActions =
        ["next", "previous", "black", "hide", "background", "notices", "captions", "logo", "clear", "slide", "item", "next-item", "previous-item", "section", "message", "clear-message", "stopwatch", "stopwatch-reset", "stopwatch-restart", "music", "music-play", "music-stop", "music-next", "signal", "transpose-up", "transpose-down", "transpose-reset"];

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
