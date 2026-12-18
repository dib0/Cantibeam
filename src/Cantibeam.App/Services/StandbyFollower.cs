using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace Cantibeam.App.Services;

/// <summary>Where a standby computer stands with the main computer it follows.</summary>
public enum StandbyStatus
{
    /// <summary>No answer yet.</summary>
    Connecting,

    /// <summary>The main computer answers and is alive.</summary>
    Following,

    /// <summary>The main computer answers but its program has not said it is alive for a while (or does not answer now).</summary>
    MainQuiet,

    /// <summary>The main computer stopped answering for longer than the takeover time.</summary>
    MainLost,

    /// <summary>The main computer closed Cantibeam on purpose: nothing is taken over.</summary>
    MainClosed,

    /// <summary>The main computer refuses the token, or its control API is off.</summary>
    Refused,

    /// <summary>The main computer shows another certificate than the one trusted at the first connection.</summary>
    CertificateChanged,
}

/// <summary>A slide as the main computer's control API describes it.</summary>
public sealed record StandbySlide(string Label, IReadOnlyList<string> Lines);

/// <summary>What is live on the main computer, from its control API state.</summary>
public sealed record StandbyState
{
    public string? Title { get; init; }

    public int Index { get; init; }

    /// <summary>The live item's place in the schedule, or -1.</summary>
    public int LiveItem { get; init; } = -1;

    public bool IsBlack { get; init; }

    public bool IsTextHidden { get; init; }

    public bool IsLogoShown { get; init; }

    public bool IsBackgroundHidden { get; init; }

    public bool AreNoticesHidden { get; init; }

    /// <summary>Changes whenever the main computer's schedule changes.</summary>
    public long ScheduleRevision { get; init; }

    public IReadOnlyList<StandbySlide> Slides { get; init; } = [];

    public IReadOnlyList<string> ScheduleTitles { get; init; } = [];

    /// <summary>Whether anything is on the main computer's screen.</summary>
    public bool IsLive => Title is not null || LiveItem >= 0;

    /// <summary>Reads the <c>state</c> object of the control API.</summary>
    public static StandbyState Parse(JsonElement state)
    {
        static bool Flag(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
        static int Number(JsonElement e, string name, int fallback) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : fallback;
        static IReadOnlyList<string> Strings(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
                ? [.. v.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() ?? string.Empty : string.Empty)]
                : [];

        return new StandbyState
        {
            Title = state.TryGetProperty("title", out var title) && title.ValueKind == JsonValueKind.String ? title.GetString() : null,
            Index = Number(state, "index", 0),
            LiveItem = Number(state, "liveItem", -1),
            IsBlack = Flag(state, "isBlack"),
            IsTextHidden = Flag(state, "isTextHidden"),
            IsLogoShown = Flag(state, "isLogoShown"),
            IsBackgroundHidden = Flag(state, "isBackgroundHidden"),
            AreNoticesHidden = Flag(state, "areNoticesHidden"),
            ScheduleRevision = state.TryGetProperty("scheduleRevision", out var revision) && revision.ValueKind == JsonValueKind.Number && revision.TryGetInt64(out var r) ? r : 0,
            Slides = state.TryGetProperty("slides", out var slides) && slides.ValueKind == JsonValueKind.Array
                ? [.. slides.EnumerateArray().Select(s => new StandbySlide(
                    s.TryGetProperty("label", out var label) && label.ValueKind == JsonValueKind.String ? label.GetString() ?? string.Empty : string.Empty,
                    Strings(s, "lines")))]
                : [],
            ScheduleTitles = state.TryGetProperty("schedule", out var schedule) && schedule.ValueKind == JsonValueKind.Array
                ? [.. schedule.EnumerateArray().Select(i => i.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? string.Empty : string.Empty)]
                : [],
        };
    }
}

/// <summary>
/// Follows another Cantibeam (the main computer) through its control API: what is live, and its schedule. When the
/// main computer stops answering, or its program stops saying it is alive, for longer than the takeover time,
/// <see cref="MainLost"/> is raised; when it answers again, <see cref="MainBack"/>. A main computer that closes
/// Cantibeam on purpose is not taken for lost. Events are raised on the thread pool.
/// </summary>
public sealed class StandbyFollower : IDisposable
{
    /// <summary>How long one state request may wait for a change: short, so a silent main computer is noticed soon.</summary>
    public const int PollWaitSeconds = 2;

    private readonly HttpClient _http;
    private readonly TimeSpan _takeoverAfter;
    private readonly string _scheduleFile;
    private CancellationTokenSource? _stop;
    private Task _loop = Task.CompletedTask;
    private string? _pin;
    private bool _certificateRefused;

    /// <param name="mainAddress">The main computer's remote control address, such as https://192.168.1.20:1113.</param>
    /// <param name="pinnedCertificate">The main computer's certificate trusted before; null trusts the first one shown.</param>
    /// <param name="scheduleFile">Where the main computer's schedule is kept here.</param>
    /// <param name="handler">For tests; null connects as usual.</param>
    public StandbyFollower(Uri mainAddress, string token, string? pinnedCertificate, TimeSpan takeoverAfter, string scheduleFile, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(mainAddress);
        _pin = pinnedCertificate;
        _takeoverAfter = takeoverAfter;
        _scheduleFile = scheduleFile;
        handler ??= new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(3),
            SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = CheckCertificate },
        };
        _http = new HttpClient(handler)
        {
            BaseAddress = new Uri(mainAddress.GetLeftPart(UriPartial.Authority) + "/"),
            Timeout = Timeout.InfiniteTimeSpan,
        };
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    public event Action<StandbyState>? StateReceived;

    /// <summary>The main computer's schedule was saved to this file (after it changed there).</summary>
    public event Action<string>? ScheduleReceived;

    public event Action? MainLost;

    public event Action? MainBack;

    public event Action<StandbyStatus>? StatusChanged;

    /// <summary>The main computer's certificate was trusted at the first connection: its SHA-256, to keep.</summary>
    public event Action<string>? CertificatePinned;

    public StandbyStatus Status { get; private set; } = StandbyStatus.Connecting;

    /// <summary>The last state received, or null.</summary>
    public StandbyState? Last { get; private set; }

    public void Start()
    {
        if (_stop is not null)
        {
            return;
        }

        _stop = new CancellationTokenSource();
        var token = _stop.Token;
        _loop = Task.Run(() => RunAsync(token), CancellationToken.None);
    }

    /// <summary>Stops following and waits for the loop to end.</summary>
    public async Task StopAsync()
    {
        if (_stop is not { } stop)
        {
            return;
        }

        await stop.CancelAsync().ConfigureAwait(false);
        try
        {
            await _loop.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Stopped.
        }

        stop.Dispose();
        _stop = null;
    }

    public void Dispose()
    {
        try
        {
            StopAsync().Wait(TimeSpan.FromSeconds(5));
        }
        catch (AggregateException)
        {
            // Stopped all the same.
        }

        _http.Dispose();
    }

    /// <summary>The SHA-256 of a certificate as hex, the form <see cref="CertificatePinned"/> gives.</summary>
    public static string Fingerprint(X509Certificate certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        return Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()));
    }

    // The main computer's certificate is its own (self-signed): trusted at first sight, then only that one.
    private bool CheckCertificate(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        if (certificate is null)
        {
            return false;
        }

        var fingerprint = Fingerprint(certificate);
        if (_pin is null)
        {
            _pin = fingerprint;
            CertificatePinned?.Invoke(fingerprint);
            return true;
        }

        _certificateRefused = !string.Equals(_pin, fingerprint, StringComparison.OrdinalIgnoreCase);
        return !_certificateRefused;
    }

    private void SetStatus(StandbyStatus status)
    {
        if (Status != status)
        {
            Status = status;
            StatusChanged?.Invoke(status);
        }
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        long version = 0;
        long? scheduleRevision = null;
        var lastAlive = Stopwatch.GetTimestamp();
        var everAlive = false;
        var lost = false;
        var closed = false;
        while (!cancellationToken.IsCancellationRequested)
        {
            var answered = false;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(PollWaitSeconds + 4));
                using var response = await _http.GetAsync($"api/v1/state?v={version}&wait={PollWaitSeconds}", timeout.Token).ConfigureAwait(false);
                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.NotFound or HttpStatusCode.TooManyRequests)
                {
                    // Its program is running (it answers), but will not be followed: not a reason to take over.
                    lastAlive = Stopwatch.GetTimestamp();
                    SetStatus(StandbyStatus.Refused);
                    await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                response.EnsureSuccessStatusCode();
                var json = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                using var document = JsonDocument.Parse(json);
                var root = document.RootElement;
                answered = true;
                version = root.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;
                closed = root.TryGetProperty("closing", out var c) && c.ValueKind == JsonValueKind.True;
                var quiet = root.TryGetProperty("quiet", out var q) && q.ValueKind == JsonValueKind.Number && q.TryGetInt64(out var ms) ? ms : 0;
                var state = root.TryGetProperty("state", out var s) && s.ValueKind == JsonValueKind.Object ? StandbyState.Parse(s) : new StandbyState();
                var alive = !closed && quiet < _takeoverAfter.TotalMilliseconds;
                if (alive)
                {
                    lastAlive = Stopwatch.GetTimestamp();
                    everAlive = true;
                    if (lost)
                    {
                        lost = false;
                        MainBack?.Invoke();
                    }

                    SetStatus(StandbyStatus.Following);
                    Last = state;
                    StateReceived?.Invoke(state);
                    if (state.ScheduleRevision != scheduleRevision && await DownloadScheduleAsync(cancellationToken).ConfigureAwait(false))
                    {
                        scheduleRevision = state.ScheduleRevision;
                    }
                }
                else
                {
                    SetStatus(closed ? StandbyStatus.MainClosed : lost ? StandbyStatus.MainLost : StandbyStatus.MainQuiet);
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // No answer in time.
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (HttpRequestException ex) when (ex.InnerException is AuthenticationException && _certificateRefused)
            {
                SetStatus(StandbyStatus.CertificateChanged);
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException)
            {
                // Not reachable, or an answer that could not be read: counts as no answer.
            }

            if (everAlive && !lost && !closed && Stopwatch.GetElapsedTime(lastAlive) >= _takeoverAfter)
            {
                lost = true;
                SetStatus(StandbyStatus.MainLost);
                MainLost?.Invoke();
            }
            else if (!answered && !lost && !closed && Status != StandbyStatus.CertificateChanged)
            {
                SetStatus(everAlive ? StandbyStatus.MainQuiet : StandbyStatus.Connecting);
            }

            if (!answered)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    // Saves the main computer's schedule, media included; false when it could not be fetched (tried again later).
    private async Task<bool> DownloadScheduleAsync(CancellationToken cancellationToken)
    {
        var temp = _scheduleFile + ".download";
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            using var response = await _http.GetAsync("api/v1/schedule", HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return response.StatusCode == HttpStatusCode.NotFound; // An older main computer: nothing to fetch.
            }

            Directory.CreateDirectory(Path.GetDirectoryName(_scheduleFile)!);
            await using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await response.Content.CopyToAsync(file, timeout.Token).ConfigureAwait(false);
            }

            File.Move(temp, _scheduleFile, overwrite: true);
            ScheduleReceived?.Invoke(_scheduleFile);
            return true;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
