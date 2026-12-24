namespace Cantibeam.Portal.Infrastructure;

/// <summary>
/// Security headers on every answer. The content security policy allows only the portal's own scripts, styles
/// and fonts, and connections (including Blazor's WebSocket, which CSP level 3 counts as 'self') only to the portal
/// itself; forms may also post (and redirect) to the loopback address, where the Cantibeam app waits for the
/// OAuth code. CSP cannot name IPv6 addresses, so <c>[::1]</c> is left out: the app always uses 127.0.0.1.
/// </summary>
public sealed class SecurityHeaders(RequestDelegate next)
{
    internal const string Policy =
        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; " +
        "font-src 'self'; media-src 'self' blob:; connect-src 'self'; object-src 'none'; base-uri 'self'; " +
        "frame-ancestors 'none'; form-action 'self' http://127.0.0.1:*";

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
        // Every answer depends on who is signed in, so no shared cache (a CDN such as bunny.net in front of the
        // portal) may keep one: a cached "go to the sign-in page" sent signed-in users back to it, and a cached
        // page would show one user's data to another. Set last, so static assets (and antiforgery) keep their own.
        context.Response.OnStarting(() =>
        {
            if (string.IsNullOrEmpty(context.Response.Headers.CacheControl))
            {
                context.Response.Headers.CacheControl = "no-store, private";
            }

            return Task.CompletedTask;
        });
        return next(context);
    }

    // On the consent page the form's answer redirects to the client, and browsers check form-action on that
    // redirect. An AI assistant may wait on any https address, or on http://localhost on the user's own computer
    // (127.0.0.1 is always allowed), so that one origin is allowed on this page only. Only a cleanly parsed origin
    // goes in, never the raw text, so the policy cannot be bent; the page itself still refuses addresses the client
    // did not register. IPv6 literals cannot be written in a policy and are left out.
    internal static string ConsentRedirectOrigin(HttpRequest request)
    {
        // The mobile app waits on an address of its own scheme, which is fixed: the scheme alone goes in.
        if (request.Path.Equals("/oauth/authorize", StringComparison.OrdinalIgnoreCase)
            && request.Query["redirect_uri"].ToString() == Cantibeam.Sync.Contracts.MemberApi.MobileRedirect)
        {
            return " cantibeam:";
        }

        if (!request.Path.Equals("/oauth/authorize", StringComparison.OrdinalIgnoreCase)
            || !Uri.TryCreate(request.Query["redirect_uri"].ToString(), UriKind.Absolute, out var uri)
            || uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4))
        {
            return string.Empty;
        }

        var allowed = uri.Scheme == Uri.UriSchemeHttps
            || (uri.Scheme == Uri.UriSchemeHttp && uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase));
        return allowed ? " " + uri.GetLeftPart(UriPartial.Authority) : string.Empty;
    }
}
