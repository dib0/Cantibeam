using System.Security.Claims;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Organisations;
using Microsoft.AspNetCore.Localization;

namespace Cantibeam.Portal.Infrastructure;

/// <summary>
/// The language of a request: a signed-in user's own choice or else their organisation's; for visitors the
/// language picked on the sign-in page (a cookie), else the browser's.
/// </summary>
public sealed class UserLanguageProvider : RequestCultureProvider
{
    /// <summary>The cookie that keeps a visitor's language choice.</summary>
    public const string CookieName = ".Cantibeam.Language";

    public override async Task<ProviderCultureResult?> DetermineProviderCultureResult(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        if (httpContext.User.Identity?.IsAuthenticated == true
            && Guid.TryParse(httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
        {
            var members = httpContext.RequestServices.GetRequiredService<MemberService>();
            if (await members.LanguageOfAsync(userId, httpContext.RequestAborted).ConfigureAwait(false) is { } language)
            {
                return new ProviderCultureResult(language);
            }
        }

        return httpContext.Request.Cookies.TryGetValue(CookieName, out var chosen) && PortalText.IsSupported(chosen)
            ? new ProviderCultureResult(chosen)
            : null;
    }
}
