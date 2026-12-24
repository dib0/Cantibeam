using System.Security.Claims;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Administration;
using Cantibeam.Portal.Services.Hosting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.Options;

namespace Cantibeam.Portal.Infrastructure;

/// <summary>
/// The sign-in of the portal's administrator. It is apart from the members' sign-in: its own cookie, sent only to
/// <c>/admin</c>, which says nothing to the rest of the portal, just as a member's cookie says nothing here.
/// </summary>
public static class AdminAccess
{
    /// <summary>The authentication scheme of the administrator's cookie.</summary>
    public const string Scheme = "Cantibeam.Admin";

    /// <summary>Where the administration pages live.</summary>
    public const string Path = "/admin";

    /// <summary>The claim that ties a session to the account's stamp; a new stamp ends the session.</summary>
    public const string StampClaim = "cantibeam:admin-stamp";

    /// <summary>A session ends this long after the last page was opened.</summary>
    public static readonly TimeSpan IdleTime = TimeSpan.FromHours(1);

    /// <summary>Adds the administrator's cookie.</summary>
    public static AuthenticationBuilder AddAdminCookie(this AuthenticationBuilder builder) =>
        builder.AddCookie(Scheme, o =>
        {
            o.Cookie.Name = ".Cantibeam.Portal.Admin";
            o.Cookie.Path = Path;
            o.Cookie.HttpOnly = true;
            // Strict: a link on another site never arrives signed in.
            o.Cookie.SameSite = SameSiteMode.Strict;
            o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            o.ExpireTimeSpan = IdleTime;
            o.SlidingExpiration = true;
            o.LoginPath = Path + "/login";
            o.AccessDeniedPath = Path + "/login";
            o.Events.OnValidatePrincipal = ValidateAsync;
        });

    /// <summary>The principal of a session, as the cookie keeps it.</summary>
    public static ClaimsPrincipal Principal(AdminSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, session.Id.ToString()),
            new Claim(ClaimTypes.Name, session.Email),
            new Claim(StampClaim, session.Stamp),
        ], Scheme));
    }

    /// <summary>The administrator's id in a principal, or null when it is not an administrator's.</summary>
    public static Guid? IdOf(ClaimsPrincipal? user) =>
        user?.Identity is { IsAuthenticated: true, AuthenticationType: Scheme } && Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    // Every request: the account must still exist, be the one in the settings, and not have signed out since.
    private static async Task ValidateAsync(CookieValidatePrincipalContext context)
    {
        var accounts = context.HttpContext.RequestServices.GetRequiredService<AdministratorAccounts>();
        var session = IdOf(context.Principal) is { } id
            ? await accounts.FindSessionAsync(id, context.Principal!.FindFirstValue(StampClaim), context.HttpContext.RequestAborted).ConfigureAwait(false)
            : null;
        if (session is null)
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(Scheme).ConfigureAwait(false);
        }
    }
}

/// <summary>
/// Stands in front of everything under <c>/admin</c>. Without an administrator in the settings, or on another host
/// name than the one set for administration, the pages do not exist. Otherwise the request goes on as the
/// administrator or as nobody (never as a signed-in member), and only the sign-in and set-up pages open without
/// a session.
/// </summary>
public sealed class AdminGate(RequestDelegate next, AdministratorAccounts accounts, IOptions<PortalOptions> options)
{
    private static readonly string[] Open = [AdminAccess.Path + "/login", AdminAccess.Path + "/setup"];

    private readonly string _host = (options.Value.AdminHost ?? string.Empty).Trim();

    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!context.Request.Path.StartsWithSegments(AdminAccess.Path, StringComparison.OrdinalIgnoreCase))
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        if (!accounts.Enabled || (_host.Length > 0 && !string.Equals(context.Request.Host.Host, _host, StringComparison.OrdinalIgnoreCase)))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        context.Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
        var result = await context.AuthenticateAsync(AdminAccess.Scheme).ConfigureAwait(false);
        context.User = result.Succeeded ? result.Principal : new ClaimsPrincipal(new ClaimsIdentity());
        if (!result.Succeeded && !Open.Any(p => context.Request.Path.Equals(p, StringComparison.OrdinalIgnoreCase)))
        {
            if (HttpMethods.IsGet(context.Request.Method))
            {
                context.Response.Redirect(AdminAccess.Path + "/login");
            }
            else
            {
                // A bare answer: the "page not found" page is for people, not for a form post.
                if (context.Features.Get<Microsoft.AspNetCore.Diagnostics.IStatusCodePagesFeature>() is { } pages)
                {
                    pages.Enabled = false;
                }

                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            }

            return;
        }

        await next(context).ConfigureAwait(false);
    }
}

/// <summary>The signed-in administrator of the current request, for the administration pages.</summary>
public sealed class AdminContext(IHttpContextAccessor http)
{
    /// <summary>True when the request comes from the signed-in administrator.</summary>
    public bool IsSignedIn => AdminAccess.IdOf(http.HttpContext?.User) is not null;

    /// <summary>The administrator's id; refused when nobody is signed in as administrator.</summary>
    public Guid Id => AdminAccess.IdOf(http.HttpContext?.User) ?? throw new UnauthorizedAccessException("Not signed in as administrator.");

    /// <summary>The administrator's e-mail address.</summary>
    public string Email => http.HttpContext?.User.Identity?.Name ?? string.Empty;
}
