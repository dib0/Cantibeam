using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Cantibeam.Sync.Contracts;

namespace Cantibeam.Sync.Client;

/// <summary>
/// Links the app to a portal with OAuth 2.0 for native apps (RFC 8252): the browser opens the portal's consent
/// page, which sends the code back to a one-off listener on the loopback address; PKCE (RFC 7636) binds the code
/// to this app instance, so a code seen by anyone else is useless.
/// </summary>
/// <param name="http">Sends the token request.</param>
/// <param name="timeout">How long the user has to approve; <see cref="Timeout"/> when null.</param>
public sealed class PortalLinker(HttpClient http, TimeSpan? timeout = null)
{
    /// <summary>How long the user has to approve in the browser, by default.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(5);

    private readonly TimeSpan _timeout = timeout is { } t && t > TimeSpan.Zero ? t : Timeout;

    /// <summary>
    /// Runs the whole link: opens the consent page with <paramref name="openBrowser"/>, waits for the answer and
    /// exchanges the code for tokens. Throws <see cref="PortalClientException"/> when the user declines, the time
    /// runs out or the portal refuses.
    /// </summary>
    public async Task<TokenResponseDto> LinkAsync(Uri portal, string deviceName, Func<Uri, Task> openBrowser, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(openBrowser);
        portal = PortalClient.NormalisePortal(portal);
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var state = Base64Url(RandomNumberGenerator.GetBytes(16));

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var redirect = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/callback";
        var authorize = new Uri(portal,
            $"oauth/authorize?client_id={SyncApi.DesktopClientId}&redirect_uri={Uri.EscapeDataString(redirect)}&response_type=code" +
            $"&code_challenge={challenge}&code_challenge_method=S256&state={state}&device_name={Uri.EscapeDataString(Shorten(deviceName))}");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_timeout);
        // Listen before the browser opens, so the answer can never arrive before anyone waits for it.
        var waiting = WaitForCallbackAsync(listener, deadline.Token);
        Dictionary<string, string> answer;
        try
        {
            try
            {
                await openBrowser(authorize).ConfigureAwait(false);
            }
            catch
            {
                // No browser: stop listening, and let the caller say why.
                await deadline.CancelAsync().ConfigureAwait(false);
                await waiting.ContinueWith(static _ => { }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).ConfigureAwait(false);
                throw;
            }

            answer = await waiting.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new PortalClientException(PortalFailure.Refused, "No answer from the browser in time.");
        }

        if (!answer.TryGetValue("state", out var returned) || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(returned), Encoding.ASCII.GetBytes(state)))
        {
            throw new PortalClientException(PortalFailure.Refused, "The answer from the browser does not belong to this request.");
        }

        if (answer.TryGetValue("error", out var error))
        {
            throw new PortalClientException(PortalFailure.Refused, error == "access_denied" ? "Linking was cancelled in the browser." : "The portal refused to link: " + error);
        }

        if (!answer.TryGetValue("code", out var code) || string.IsNullOrEmpty(code))
        {
            throw new PortalClientException(PortalFailure.Refused, "The portal sent no code.");
        }

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["code_verifier"] = verifier,
            ["redirect_uri"] = redirect,
            ["client_id"] = SyncApi.DesktopClientId,
        });
        HttpResponseMessage response;
        try
        {
            response = await http.PostAsync(new Uri(portal, "oauth/token"), form, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new PortalClientException(PortalFailure.Unreachable, "The portal could not be reached.", ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                throw new PortalClientException(PortalFailure.Refused, $"The portal refused to link ({(int)response.StatusCode}).");
            }

            return await response.Content.ReadFromJsonAsync(SyncJsonContext.Default.TokenResponseDto, cancellationToken).ConfigureAwait(false)
                   ?? throw new PortalClientException(PortalFailure.Unreachable, "The portal sent an answer that could not be read.");
        }
    }

    // How long one connection may take to send its request line; a silent one must not block the real answer.
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    // Answers loopback requests until one comes to /callback; returns its query values. A connection that fails or
    // sends nothing in time is dropped and the listener goes on.
    private static async Task<Dictionary<string, string>> WaitForCallbackAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            using var perRequest = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            perRequest.CancelAfter(RequestTimeout);
            try
            {
                if (await AnswerAsync(client, perRequest.Token).ConfigureAwait(false) is { } values)
                {
                    return values;
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                // Closed, reset or too slow: not the browser's answer.
            }
        }
    }

    // Reads one request; returns the query values when it is the callback, otherwise answers 404 and returns null.
    private static async Task<Dictionary<string, string>?> AnswerAsync(TcpClient client, CancellationToken cancellationToken)
    {
        await using var stream = client.GetStream();
        var requestLine = await ReadRequestLineAsync(stream, cancellationToken).ConfigureAwait(false);
        var parts = requestLine?.Split(' ');
        if (parts is not { Length: 3 } || parts[0] != "GET" || !parts[1].StartsWith("/callback", StringComparison.Ordinal))
        {
            if (requestLine is not null)
            {
                await RespondAsync(stream, "404 Not Found", string.Empty, cancellationToken).ConfigureAwait(false);
            }

            return null;
        }

        var query = parts[1].Contains('?', StringComparison.Ordinal) ? parts[1][(parts[1].IndexOf('?', StringComparison.Ordinal) + 1)..] : string.Empty;
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=', StringComparison.Ordinal);
            var key = Uri.UnescapeDataString(eq < 0 ? pair : pair[..eq]);
            values.TryAdd(key, eq < 0 ? string.Empty : Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' ')));
        }

        try
        {
            await RespondAsync(stream, "200 OK", values.ContainsKey("code")
                ? "<p>Cantibeam is linked. You can close this window and go back to Cantibeam.</p>"
                : "<p>Cantibeam was not linked. You can close this window.</p>", cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // The browser went away before the page: the answer counts all the same.
        }

        return values;
    }

    // The first line of the request (at most 8 KiB); the rest is not needed.
    private static async Task<string?> ReadRequestLineAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[8192];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            length += read;
            var end = Array.IndexOf(buffer, (byte)'\n', 0, length);
            if (end >= 0)
            {
                return Encoding.ASCII.GetString(buffer, 0, end).TrimEnd('\r');
            }
        }

        return null;
    }

    private static async Task RespondAsync(NetworkStream stream, string status, string body, CancellationToken cancellationToken)
    {
        var html = $"<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>Cantibeam</title></head><body style=\"font-family:sans-serif;margin:3em\">{body}</body></html>";
        var bytes = Encoding.UTF8.GetBytes(html);
        var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\nCache-Control: no-store\r\n\r\n");
        await stream.WriteAsync(head, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
    }

    private static string Shorten(string? name)
    {
        var trimmed = string.IsNullOrWhiteSpace(name) ? "Cantibeam" : name.Trim();
        return trimmed.Length <= 100 ? trimmed : trimmed[..100];
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
