namespace Cantibeam.Portal.Infrastructure;

/// <summary>
/// Security headers on every answer. The content security policy allows only the portal's own scripts, styles
/// and fonts, and connections (including Blazor's WebSocket, which CSP level 3 counts as 'self') only to the portal
/// itself; forms may also post (and redirect) to the loopback address, where the Cantibeam app waits for the
/// OAuth code.
/// </summary>
public sealed class SecurityHeaders(RequestDelegate next)
{
    internal const string Policy =
        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; " +
        "font-src 'self'; media-src 'self' blob:; connect-src 'self'; object-src 'none'; base-uri 'self'; " +
        "frame-ancestors 'none'; form-action 'self' http://127.0.0.1:* http://[::1]:*";

    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var headers = context.Response.Headers;
        headers.ContentSecurityPolicy = Policy + ConsentRedirectOrigin(context.Request);
        headers.XContentTypeOptions = "nosniff";
        headers.XFrameOptions = "DENY";
        headers["Referrer-Policy"] = "no-referrer";
        headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
        headers["Cross-Origin-Opener-Policy"] = "same-origin";
        return next(context);
    }

    // On the consent page the form's answer redirects to the client, and browsers check form-action on that
    // redirect. An AI assistant may wait on any https address, so that one origin is allowed on this page only.
    // Only a cleanly parsed origin goes in, never the raw text, so the policy cannot be bent; the page itself
    // still refuses addresses the client did not register.
    internal static string ConsentRedirectOrigin(HttpRequest request)
    {
        if (!request.Path.Equals("/oauth/authorize", StringComparison.OrdinalIgnoreCase)
            || !Uri.TryCreate(request.Query["redirect_uri"].ToString(), UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6))
        {
            return string.Empty;
        }

        return " " + uri.GetLeftPart(UriPartial.Authority);
    }
}
