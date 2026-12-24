using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Infrastructure;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Administration;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;

namespace Cantibeam.Portal.Api;

/// <summary>Account actions that are plain requests: signing out and choosing the language before signing in.</summary>
public static class AccountEndpoints
{
    public static void MapAccountEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/account/logout", async (HttpContext http, SignInManager<PortalUser> signIn, IAntiforgery antiforgery) =>
        {
            // A form post from the portal's own pages only.
            if (!await antiforgery.IsRequestValidAsync(http).ConfigureAwait(false))
            {
                return Results.BadRequest();
            }

            await signIn.SignOutAsync().ConfigureAwait(false);
            return Results.LocalRedirect("/account/login");
        }).DisableAntiforgery();

        routes.MapGet("/language/{code}", (HttpContext http, string code, string? returnUrl) =>
        {
            if (PortalText.IsSupported(code))
            {
                http.Response.Cookies.Append(UserLanguageProvider.CookieName, code, new CookieOptions
                {
                    HttpOnly = true,
                    IsEssential = true,
                    SameSite = SameSiteMode.Lax,
                    Secure = http.Request.IsHttps,
                    MaxAge = TimeSpan.FromDays(365),
                });
            }

            return Results.LocalRedirect(SafeReturnUrl(returnUrl));
        });
    }

    /// <summary>Signing out of the administration pages: ends the administrator's sessions on every device.</summary>
    public static void MapAdminEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost(AdminAccess.Path + "/logout", async (HttpContext http, AdministratorAccounts accounts, IAntiforgery antiforgery) =>
        {
            if (!await antiforgery.IsRequestValidAsync(http).ConfigureAwait(false))
            {
                return Results.BadRequest();
            }

            if (AdminAccess.IdOf(http.User) is { } id)
            {
                await accounts.SignOutAsync(id, http.RequestAborted).ConfigureAwait(false);
            }

            await http.SignOutAsync(AdminAccess.Scheme).ConfigureAwait(false);
            return Results.LocalRedirect(AdminAccess.Path + "/login");
        }).DisableAntiforgery();
    }

    /// <summary>
    /// A return address that stays on the portal: a local path, never another site (an open redirect would let a
    /// phishing link pass through the portal's sign-in).
    /// </summary>
    public static string SafeReturnUrl(string? returnUrl) =>
        !string.IsNullOrEmpty(returnUrl) && returnUrl[0] == '/' && (returnUrl.Length == 1 || (returnUrl[1] != '/' && returnUrl[1] != '\\'))
        && !returnUrl.Any(char.IsControl)
            ? returnUrl
            : "/";

    /// <summary>The address of the confirmation link for a new account, on the portal's public address.</summary>
    public static Uri ConfirmEmailUrl(Uri portalBase, Guid userId, string code)
    {
        ArgumentNullException.ThrowIfNull(portalBase);
        return new Uri(portalBase, $"account/confirm-email?user={userId}&code={Uri.EscapeDataString(code ?? string.Empty)}");
    }
}
