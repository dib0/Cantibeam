using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Cantibeam.Sync.Contracts;

namespace Cantibeam.Sync.Client;

/// <summary>
/// One attempt to link the mobile app: the address to open in the phone's browser, and what is needed to check and
/// use the answer.
/// </summary>
/// <param name="Portal">The portal, ending in a slash.</param>
/// <param name="Authorize">The portal's consent page for this attempt.</param>
/// <param name="Verifier">The PKCE verifier; it never leaves the app until the code is exchanged.</param>
/// <param name="State">Sent along and expected back, so an answer to another attempt is refused.</param>
public sealed record MobileLinkAttempt(Uri Portal, Uri Authorize, string Verifier, string State);

/// <summary>
/// Links the mobile app to a portal with OAuth 2.0 for native apps (RFC 8252): the phone's browser opens the
/// portal's consent page, which sends the code to an address of the app's own scheme
/// (<see cref="MemberApi.MobileRedirect"/>); PKCE (RFC 7636) binds the code to this app instance, so a code seen by
/// another app is useless. The app opens the browser itself (each phone system has its own way), so this is two
/// steps: <see cref="Begin"/> before, <see cref="CompleteAsync"/> with the address the browser came back with.
/// </summary>
public static class MobileLinker
{
    /// <summary>Starts an attempt to link the app on a device called <paramref name="deviceName"/>.</summary>
    public static MobileLinkAttempt Begin(Uri portal, string? deviceName)
    {
        portal = PortalClient.NormalisePortal(portal);
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var state = Base64Url(RandomNumberGenerator.GetBytes(16));
        var name = string.IsNullOrWhiteSpace(deviceName) ? "Cantibeam" : deviceName.Trim();
        var authorize = new Uri(portal,
            $"oauth/authorize?client_id={MemberApi.MobileClientId}&redirect_uri={Uri.EscapeDataString(MemberApi.MobileRedirect)}&response_type=code" +
            $"&code_challenge={challenge}&code_challenge_method=S256&state={state}&device_name={Uri.EscapeDataString(name.Length <= 100 ? name : name[..100])}");
        return new MobileLinkAttempt(portal, authorize, verifier, state);
    }

    /// <summary>The values in the query of the address the browser came back with (<c>cantibeam://link?code=...&amp;state=...</c>).</summary>
    public static Dictionary<string, string> AnswerOf(Uri callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in callback.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=', StringComparison.Ordinal);
            values.TryAdd(Uri.UnescapeDataString(eq < 0 ? pair : pair[..eq]), eq < 0 ? string.Empty : Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' ')));
        }

        return values;
    }

    /// <summary>
    /// Checks the browser's answer and exchanges its code for tokens. Throws <see cref="PortalClientException"/> when
    /// the member declined, the answer belongs to another attempt, or the portal refuses.
    /// </summary>
    public static async Task<TokenResponseDto> CompleteAsync(HttpClient http, MobileLinkAttempt attempt, IReadOnlyDictionary<string, string> answer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(attempt);
        ArgumentNullException.ThrowIfNull(answer);
        if (!answer.TryGetValue("state", out var returned) || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(returned), Encoding.UTF8.GetBytes(attempt.State)))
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
            ["code_verifier"] = attempt.Verifier,
            ["redirect_uri"] = MemberApi.MobileRedirect,
            ["client_id"] = MemberApi.MobileClientId,
        });
        HttpResponseMessage response;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(MemberClient.MobileTimeout);
        try
        {
            response = await http.PostAsync(new Uri(attempt.Portal, "oauth/token"), form, limit.Token).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new PortalClientException(PortalFailure.Unreachable, "The portal could not be reached.", ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new PortalClientException(PortalFailure.Unreachable, "The portal did not answer in time.", ex);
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

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
