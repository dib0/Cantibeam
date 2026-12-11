using Microsoft.AspNetCore.Identity;

namespace Cantibeam.Portal.Services.Security;

/// <summary>The portal's account rules, shared by the web host and the tests.</summary>
public static class PortalIdentity
{
    /// <summary>The shortest password accepted.</summary>
    public const int MinPasswordLength = 10;

    /// <summary>
    /// Passwords follow NIST SP 800-63B: long rather than complicated (no forced digits or capitals, which only
    /// lead to "Password1!"). Unique e-mail addresses; five wrong tries lock an account for 15 minutes.
    /// </summary>
    public static void Apply(IdentityOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.User.RequireUniqueEmail = true;
        options.Password.RequiredLength = MinPasswordLength;
        options.Password.RequireDigit = false;
        options.Password.RequireLowercase = false;
        options.Password.RequireUppercase = false;
        options.Password.RequireNonAlphanumeric = false;
        options.Password.RequiredUniqueChars = 4;
        options.Lockout.AllowedForNewUsers = true;
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        // Registrations confirm their address before the first sign-in (EmailConfirmationService).
        options.SignIn.RequireConfirmedEmail = true;
        options.SignIn.RequireConfirmedAccount = false;
    }
}
