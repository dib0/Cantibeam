using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;

namespace Cantibeam.Portal.Infrastructure;

/// <summary>The signed-in user of a page or circuit, for the view models.</summary>
public sealed class CurrentUser(AuthenticationStateProvider authentication)
{
    /// <summary>The user's id; throws when nobody is signed in (pages that use it require sign-in).</summary>
    public async Task<Guid> IdAsync()
    {
        var state = await authentication.GetAuthenticationStateAsync().ConfigureAwait(false);
        return IdOf(state.User) ?? throw new UnauthorizedAccessException("Not signed in.");
    }

    /// <summary>The user id in a principal, or null.</summary>
    public static Guid? IdOf(ClaimsPrincipal? user) =>
        user?.Identity?.IsAuthenticated == true && Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
}
