using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Cantibeam.Mobile.Ui.Services;

/// <summary>A slide of the item that is live.</summary>
public sealed record RemoteSlide(string Label, IReadOnlyList<string> Lines);

/// <summary>An item of the schedule that is open in Cantibeam on the computer.</summary>
public sealed record RemoteItem(string Title, string Kind);

/// <summary>What Cantibeam on the church computer shows now.</summary>
/// <param name="Index">The live slide, from 0.</param>
/// <param name="LiveItem">The position of the live item in <paramref name="Schedule"/>, from 0; -1 when nothing is live.</param>
public sealed record RemoteState(
    string Title, int Index, bool IsBlack, bool IsContentHidden, bool IsLogoShown, int LiveItem,
    IReadOnlyList<RemoteSlide> Slides, IReadOnlyList<RemoteItem> Schedule);

/// <summary>A call to the church computer that did not work; the message is English, for the page to translate.</summary>
public sealed class RemoteException : Exception
{
    public RemoteException()
    {
    }

    public RemoteException(string message)
        : base(message)
    {
    }

    public RemoteException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// The live screen of Cantibeam on the church computer, driven from the phone over the church's own network with
/// the control API (docs/control-api.md): the address and the token come from Options &gt; Network there. Nothing
/// of this passes the portal. Cantibeam makes its own certificate, so the phone trusts the one it sees the first
/// time and refuses another one after that, as the standby computer does.
/// </summary>
public sealed class RemoteControl(IMobilePlatform platform) : IDisposable
{
    /// <summary>The port Cantibeam's remote control listens on unless it was changed.</summary>
    public const int DefaultPort = 1113;

    internal const string AddressKey = "cantibeam.remote.address";
    internal const string TokenKey = "cantibeam.remote.token";
    internal const string CertificateKey = "cantibeam.remote.certificate";

    private HttpClient? _http;
    private string? _token;
    private string? _trusted;
    private string? _seen;
    private bool _started;

    /// <summary>
    /// Makes the handler of the connection, given the check of the computer's certificate (its SHA-256 hash, in
    /// hexadecimal; true to go on). Tests put a server of their own here.
    /// </summary>
    internal Func<Func<string, bool>, HttpMessageHandler> MakeHandler { get; set; } = check => new HttpClientHandler
    {
        ServerCertificateCustomValidationCallback = (_, certificate, _, _) => certificate is not null && check(Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()))),
    };

    /// <summary>The computer's address, such as https://192.168.1.20:1113; null until one is set.</summary>
    public Uri? Address { get; private set; }

    /// <summary>True once an address and a token are set.</summary>
    public bool IsSetUp => Address is not null && !string.IsNullOrEmpty(_token);

    /// <summary>Reads the kept address and token, once.</summary>
    public async Task StartAsync()
    {
        if (_started)
        {
            return;
        }

        _started = true;
        Address = Uri.TryCreate(await platform.ReadAsync(AddressKey), UriKind.Absolute, out var kept) ? kept : null;
        _token = await platform.ReadAsync(TokenKey);
        _trusted = await platform.ReadAsync(CertificateKey);
    }

    /// <summary>
    /// The address as the app uses it: "192.168.1.20" becomes https://192.168.1.20:1113/. Null when it is no address.
    /// </summary>
    public static Uri? Normalise(string? typed)
    {
        var text = (typed ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return null;
        }

        if (!text.Contains("://", StringComparison.Ordinal))
        {
            text = "https://" + text;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var address) || (address.Scheme != Uri.UriSchemeHttps && address.Scheme != Uri.UriSchemeHttp)
            || address.Host.Length == 0 || address.UserInfo.Length > 0)
        {
            return null;
        }

        // Without a port in what was typed, Cantibeam's own; "https://host" alone would mean 443.
        var hasPort = text[(text.IndexOf("://", StringComparison.Ordinal) + 3)..].Split('/')[0].LastIndexOf(':') > text.LastIndexOf(']');
        return new UriBuilder(address.Scheme, address.Host, hasPort ? address.Port : DefaultPort).Uri;
    }

    /// <summary>
    /// Sets the computer to control and asks it for its state, to see that the address and the token are right.
    /// Nothing is kept when that does not work. The certificate the computer shows now is the one trusted from here on.
    /// </summary>
    public async Task<RemoteState> SetUpAsync(string? address, string? token, CancellationToken cancellationToken = default)
    {
        await StartAsync();
        var computer = Normalise(address) ?? throw new RemoteException("Enter the address Cantibeam shows under Options > Network, such as 192.168.1.20.");
        var secret = (token ?? string.Empty).Trim();
        if (secret.Length == 0 || secret.Length > 500 || secret.Any(char.IsWhiteSpace))
        {
            throw new RemoteException("Paste the control token from Options > Network in Cantibeam.");
        }

        var (oldAddress, oldToken, oldTrusted) = (Address, _token, _trusted);
        (Address, _token, _trusted, _seen) = (computer, secret, null, null);
        Reset();
        try
        {
            var state = await StateAsync(cancellationToken);
            await platform.WriteAsync(AddressKey, computer.AbsoluteUri);
            await platform.WriteAsync(TokenKey, secret);
            return state;
        }
        catch (RemoteException)
        {
            (Address, _token, _trusted, _seen) = (oldAddress, oldToken, oldTrusted, null);
            Reset();
            throw;
        }
    }

    /// <summary>Forgets the computer, its token and its certificate.</summary>
    public async Task ForgetAsync()
    {
        (Address, _token, _trusted, _seen) = (null, null, null, null);
        Reset();
        await platform.WriteAsync(AddressKey, null);
        await platform.WriteAsync(TokenKey, null);
        await platform.WriteAsync(CertificateKey, null);
    }

    /// <summary>What the computer shows now.</summary>
    public async Task<RemoteState> StateAsync(CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, "api/v1/state"), cancellationToken);
        try
        {
            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            return Read(json.RootElement.GetProperty("state"));
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new RemoteException("This is not Cantibeam's remote control. Check the address.", ex);
        }
    }

    /// <summary>
    /// Sends a command: next, previous, next-item, previous-item, black, hide, logo, clear; or item or slide with
    /// <paramref name="index"/> (from 0).
    /// </summary>
    public async Task CommandAsync(string action, int? index = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(action);
        var body = index is { } at
            ? string.Create(CultureInfo.InvariantCulture, $$"""{"action":{{JsonSerializer.Serialize(action)}},"index":{{at}}}""")
            : $$"""{"action":{{JsonSerializer.Serialize(action)}}}""";
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, "api/v1/command") { Content = new StringContent(body, Encoding.UTF8, "application/json") }, cancellationToken);
    }

    public void Dispose() => _http?.Dispose();

    private async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> make, CancellationToken cancellationToken)
    {
        await StartAsync();
        if (!IsSetUp)
        {
            throw new RemoteException("Set the church computer first.");
        }

        _http ??= new HttpClient(MakeHandler(Trust)) { BaseAddress = Address, Timeout = TimeSpan.FromSeconds(6) };
        HttpResponseMessage response;
        using var request = make();
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        try
        {
            response = await _http.SendAsync(request, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new RemoteException(_trusted is not null && _seen is not null && _seen != _trusted
                ? "The church computer shows another certificate than before. If Cantibeam was installed again, set the computer again here."
                : "The church computer does not answer. Is the phone on the church's own network, and is Cantibeam open?", ex);
        }

        if (_trusted is null && _seen is not null)
        {
            // The first answer: this is the computer's certificate from here on.
            _trusted = _seen;
            await platform.WriteAsync(CertificateKey, _trusted);
        }

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        var status = response.StatusCode;
        response.Dispose();
        throw new RemoteException(status switch
        {
            HttpStatusCode.Unauthorized => "The control token is not right. Copy it again from Options > Network in Cantibeam.",
            HttpStatusCode.TooManyRequests => "Too many tries with a wrong token. Wait five minutes.",
            HttpStatusCode.NotFound => "Control with a token is turned off in Cantibeam. Turn it on under Options > Network.",
            _ => "The church computer refused the command.",
        });
    }

    // The certificate the computer shows: the first one is trusted, another one later is not.
    private bool Trust(string hash)
    {
        _seen = hash;
        return _trusted is null || string.Equals(_trusted, hash, StringComparison.OrdinalIgnoreCase);
    }

    private void Reset()
    {
        _http?.Dispose();
        _http = null;
    }

    private static RemoteState Read(JsonElement state)
    {
        static string Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : string.Empty;
        static bool Flag(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
        static int Number(JsonElement e, string name, int otherwise) => e.TryGetProperty(name, out var v) && v.TryGetInt32(out var n) ? n : otherwise;
        static IEnumerable<JsonElement> List(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];

        return new RemoteState(
            Text(state, "title"), Number(state, "index", 0), Flag(state, "isBlack"), Flag(state, "isTextHidden"), Flag(state, "isLogoShown"), Number(state, "liveItem", -1),
            [.. List(state, "slides").Select(s => new RemoteSlide(Text(s, "label"), [.. List(s, "lines").Where(l => l.ValueKind == JsonValueKind.String).Select(l => l.GetString()!)]))],
            [.. List(state, "schedule").Select(i => new RemoteItem(Text(i, "title"), Text(i, "kind")))]);
    }
}
