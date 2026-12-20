using Cantibeam.App.ViewModels;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Avalonia.Threading;
using Cantibeam.Mcp;

namespace Cantibeam.App.Services;

/// <summary>
/// The servers Cantibeam runs on the network: the lyrics page and the phone remote, and the connection for
/// AI assistants (MCP). Starts, restarts and stops them to match the settings, and keeps the phones up to
/// date with what is live. What the phones see and what their commands do come from <see cref="Attach"/>.
/// </summary>
public sealed class NetworkServers : IDisposable
{
    private readonly AppServices _services;
    private RemoteServer? _remote;
    private DispatcherTimer? _remoteTimer;
    private X509Certificate2? _certificate;
    private McpServerHost? _mcp;
    private Func<object>? _state;
    private Action<RemoteCommand>? _execute;
    private Func<Stream, CancellationToken, Task>? _scheduleWriter;

    public NetworkServers(AppServices services) => _services = services;

    /// <summary>Sets what the phones are shown and what their commands do (on the UI thread).</summary>
    public void Attach(Func<object> state, Action<RemoteCommand> execute, Func<Stream, CancellationToken, Task>? scheduleWriter = null)
    {
        _state = state;
        _execute = execute;
        _scheduleWriter = scheduleWriter;
    }

    /// <summary>Whether the lyrics page and remote are running.</summary>
    public bool IsRemoteRunning => _remote?.IsRunning == true;

    /// <summary>Whether the connection for AI assistants is running.</summary>
    public bool IsMcpRunning => _mcp?.IsRunning == true;

    /// <summary>Offers the live picture to the lyrics page when the options allow it; returns its id for the state.</summary>
    public string? OfferPicture(string? path) => _remote?.OfferPicture(_services.Settings.LyricsPageShowPictures ? path : null);

    /// <summary>The questions the phones send.</summary>
    public QuestionBoard Questions { get; } = new();

    /// <summary>Where phones can send a question; null while the lyrics page is off.</summary>
    public string? QuestionsAddress => _remote is { IsRunning: true } remote && remote.Addresses is [var first, ..] ? first + "ask" : null;

    /// <summary>The addresses phones can open now, for QR codes; empty while the lyrics page is off.</summary>
    public IReadOnlyList<PhoneLink> PhoneLinks { get; private set; } = [];

    /// <summary>
    /// Starts, restarts or stops the lyrics page and remote. Returns where phones can open them (empty when
    /// off), and a problem to report when they could not start.
    /// </summary>
    public async Task<(string Addresses, string? Problem)> ApplyRemoteAsync()
    {
        var settings = _services.Settings;
        if (!settings.RemoteEnabled)
        {
            _remoteTimer?.Stop();
            if (_remote is not null)
            {
                await _remote.StopAsync();
            }

            PhoneLinks = [];
            return (string.Empty, null);
        }

        _remote ??= new RemoteServer(command => Dispatcher.UIThread.InvokeAsync(() =>
        {
            _execute?.Invoke(command);
            Publish();
        }).GetTask());
        _remote.LyricsCustomHtml = settings.LyricsPageCustomHtml;
        _remote.Questions = Questions;
        _remote.ScheduleWriter = _scheduleWriter;
        _remote.LyricsLookCss = Core.Settings.LyricsPageLook.Css(settings);
        _remote.LyricsPageOptions = Core.Settings.LyricsPageLook.PageJson(settings);
        try
        {
            await _remote.StartAsync(settings.RemotePort, settings.RemoteControlPort, settings.RemotePasswordHash, CertificateFor(settings),
                settings.ControlApiEnabled ? settings.ControlTokenValue : null);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or CryptographicException)
        {
            PhoneLinks = [];
            return (string.Empty, Loc.F("The lyrics page and remote could not start on ports {0} and {1}: {2}", settings.RemotePort, settings.RemoteControlPort, ex.Message));
        }

        Publish();
        if (_remoteTimer is null)
        {
            // Cheap to build; the server only wakes the pages when something actually changed.
            _remoteTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _remoteTimer.Tick += (_, _) => Publish();
        }

        _remoteTimer.Start();
        PhoneLinks =
        [
            .. _remote.Addresses.Select(a => new PhoneLink(Loc.T("Lyrics:"), a)),
            .. _remote.Addresses.Select(a => new PhoneLink(Loc.T("Stage view:"), a + "stage")),
            .. settings.RemotePasswordHash is null ? [] : _remote.RemoteAddresses.Select(a => new PhoneLink(Loc.T("Remote:"), a)),
        ];
        var addresses = Loc.T("Lyrics:") + " " + string.Join("  ", _remote.Addresses)
            + (settings.RemotePasswordHash is null ? string.Empty : "   " + Loc.T("Remote:") + " " + string.Join("  ", _remote.RemoteAddresses));
        return (addresses, null);
    }

    /// <summary>Starts, restarts or stops the connection for AI assistants; returns a problem to report, or null.</summary>
    public async Task<string?> ApplyMcpAsync()
    {
        var settings = _services.Settings;
        if (!settings.McpEnabled || string.IsNullOrWhiteSpace(settings.McpTokenValue))
        {
            if (_mcp is not null)
            {
                await _mcp.StopAsync();
            }

            return null;
        }

        _mcp ??= new McpServerHost();
        var library = new CantibeamLibrary(_services.Paths, _services.Songs, () => Task.FromResult(_services.Bibles), () => _services.Settings);
        try
        {
            await _mcp.StartAsync(settings.McpPort, settings.McpTokenValue, library);
            return null;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException)
        {
            return Loc.F("The connection for AI assistants could not start on port {0}: {1}", settings.McpPort, ex.Message);
        }
    }

    /// <summary>
    /// Sends the phones what is live now; they are only woken when it changed. Called on the UI thread, it also says
    /// the program is alive, for a standby computer.
    /// </summary>
    public void Publish()
    {
        if (_remote is { IsRunning: true } remote && _state is { } state)
        {
            remote.Beat();
            remote.Publish(state());
        }
    }

    /// <summary>The remote control's certificate when it is served over HTTPS (made the first time), or null.</summary>
    private X509Certificate2? CertificateFor(Core.Settings.AppSettings settings) =>
        settings.RemoteHttps ? _certificate ??= RemoteCertificate.LoadOrCreate(_services.Paths.RemoteCertificateFile) : null;

    public void Dispose()
    {
        _remoteTimer?.Stop();

        // Closing on purpose: a standby computer must not take over the screen.
        _remote?.Closing();

        // Stopped on the thread pool: waiting on the UI thread for servers whose shutdown continues on the
        // UI thread would never end.
        var remote = _remote;
        var mcp = _mcp;
        Task.Run(async () =>
        {
            if (remote is not null)
            {
                await remote.DisposeAsync();
            }

            if (mcp is not null)
            {
                await mcp.DisposeAsync();
            }
        }).Wait(TimeSpan.FromSeconds(10));
        _certificate?.Dispose();
    }
}
