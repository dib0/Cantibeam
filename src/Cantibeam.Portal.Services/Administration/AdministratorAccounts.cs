using Cantibeam.Portal.Data;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Mail;
using Cantibeam.Portal.Services.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Cantibeam.Portal.Services.Administration;

/// <summary>A signed-in administrator: what a session holds, checked again on every request.</summary>
public sealed record AdminSession(Guid Id, string Email, string Stamp);

/// <summary>What the set-up page shows: the address, and the key of the authenticator app as text and as a QR address.</summary>
public sealed record AdminSetup(string Email, string Key, Uri AuthenticatorUri);

/// <summary>The outcome of a sign-in attempt.</summary>
public enum AdminSignIn
{
    Succeeded,

    /// <summary>The address, password or code was wrong; which one is never said.</summary>
    Failed,

    /// <summary>Too many wrong attempts: refused until the lock-out ends.</summary>
    LockedOut,
}

/// <summary>
/// The account of the person who runs the portal. Its address comes from the settings
/// (<see cref="PortalOptions.AdminEmail"/>); without one there is no administrator at all. The account is set up
/// through a link mailed to that address, and only there: it sets the password and an authenticator app, both
/// required. The same link is the way back in after a lost password or phone. Another address in the settings
/// removes the old account, so the old administrator is out at once.
/// </summary>
public sealed class AdministratorAccounts(
    PortalDb portal, KeyRing keys, IMailSender mail, MailThrottle throttle, IOptions<PortalOptions> options,
    IPasswordHasher<PortalUser> hasher, ILogger<AdministratorAccounts> logger)
{
    /// <summary>Wrong attempts in a row before signing in is locked.</summary>
    public const int MaxFailedAttempts = 5;

    /// <summary>How long signing in stays locked.</summary>
    public static readonly TimeSpan LockoutTime = TimeSpan.FromMinutes(15);

    /// <summary>A new set-up link is not mailed while one this young is still on its way.</summary>
    public static readonly TimeSpan LinkPause = TimeSpan.FromMinutes(10);

    /// <summary>The fewest different characters in a password, as for members.</summary>
    public const int MinUniqueCharacters = 4;

    private const string Issuer = "Cantibeam Portal admin";

    // Hashing takes a user only because of Identity's interface; the Argon2 hasher does not look at it.
    private static readonly PortalUser NoUser = new();

    /// <summary>The administrator's address from the settings, in lower case; empty when there is none.</summary>
    public string Email { get; } = (options.Value.AdminEmail ?? string.Empty).Trim().ToLowerInvariant();

    /// <summary>True when the portal has an administrator, and so administration pages.</summary>
    public bool Enabled => Email.Length > 0;

    /// <summary>
    /// Brings the account in line with the settings; called when the portal starts. Accounts of other addresses are
    /// removed. A new account, or one never set up, is mailed a set-up link, unless one is still open or the portal
    /// does not know its own address (<see cref="PortalOptions.PublicUrl"/>): then the link is asked for on the
    /// sign-in page.
    /// </summary>
    public async Task EnsureAsync(CancellationToken cancellationToken = default)
    {
        await using var db = portal.Unscoped();
        var removed = await db.Administrators.Where(a => a.Email != Email).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        if (removed > 0)
        {
            logger.LogWarning("Removed {Count} administrator account(s) that are no longer in the settings", removed);
        }

        if (!Enabled)
        {
            return;
        }

        var admin = await FindOrAddAsync(db, cancellationToken).ConfigureAwait(false);
        if (admin.SetupCompletedAt is not null || HasOpenLink(admin))
        {
            return;
        }

        if (!Uri.TryCreate(options.Value.PublicUrl.Trim(), UriKind.Absolute, out var configured) || configured.Scheme is not ("http" or "https"))
        {
            logger.LogWarning("The administrator account is not set up yet. Open /admin/login and ask for the set-up link, or set Portal:PublicUrl so the portal can mail it at start");
            return;
        }

        await SendLinkAsync(db, admin, options.Value.PublicBase(configured), "en", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Mails a set-up link when <paramref name="typedEmail"/> is the administrator's address; does nothing
    /// otherwise, so the answer never tells who the administrator is. Used for the first set-up and after a lost
    /// password or phone. Held back while a link mailed in the last <see cref="LinkPause"/> is still open, and by
    /// the daily limit on account mails per address.
    /// </summary>
    public async Task RequestSetupLinkAsync(string? typedEmail, Uri requestBase, string language, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requestBase);
        if (!Enabled || !string.Equals(typedEmail?.Trim(), Email, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        await using var db = portal.Unscoped();
        var admin = await FindOrAddAsync(db, cancellationToken).ConfigureAwait(false);
        if (admin.SetupTokenExpiresAt is { } expires && expires - Administrator.SetupLinkLifetime + LinkPause > portal.Now)
        {
            return;
        }

        if (!await throttle.TryMailAsync(Email, cancellationToken).ConfigureAwait(false))
        {
            logger.LogWarning("Administrator set-up link not sent: the address had {Limit} account e-mails today", MailThrottle.MailsPerAddressPerDay);
            return;
        }

        await SendLinkAsync(db, admin, options.Value.PublicBase(requestBase), language, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>What the set-up page shows for the token of a mailed link; null when the link is not (or no longer) valid.</summary>
    public async Task<AdminSetup?> GetSetupAsync(string? token, CancellationToken cancellationToken = default)
    {
        await using var db = portal.Unscoped();
        return await FindByTokenAsync(db, token, cancellationToken).ConfigureAwait(false) is null
            ? null
            : new AdminSetup(Email, Totp.Base32(SecretOf(token!)), Totp.SetupUri(Issuer, Email, SecretOf(token!)));
    }

    /// <summary>
    /// Finishes the set-up: stores the password and the authenticator secret, after checking a code from the app.
    /// The link is used up, and every session made before ends. Refusals are <see cref="PortalException"/>s.
    /// </summary>
    public async Task CompleteSetupAsync(string? token, string? password, string? code, CancellationToken cancellationToken = default)
    {
        await using var db = portal.Unscoped();
        var admin = await FindByTokenAsync(db, token, cancellationToken).ConfigureAwait(false)
                    ?? throw PortalException.Invalid("This link is no longer valid. Ask for a new one.");
        password ??= string.Empty;
        if (password.Length < PortalIdentity.MinPasswordLength || password.Distinct().Count() < MinUniqueCharacters)
        {
            throw PortalException.Invalid("Choose a password of at least {0} characters, with at least {1} different ones.", PortalIdentity.MinPasswordLength, MinUniqueCharacters);
        }

        var secret = SecretOf(token!);
        if (Totp.Verify(secret, code, portal.Now) is not { } step)
        {
            throw PortalException.Invalid("This code is not right. Codes change every 30 seconds.");
        }

        admin.PasswordHash = hasher.HashPassword(NoUser, password);
        admin.TotpSecretProtected = keys.ProtectPortalSecret(secret);
        admin.LastTotpStep = step;
        admin.SetupCompletedAt = portal.Now;
        admin.SetupTokenHash = string.Empty;
        admin.SetupTokenExpiresAt = null;
        admin.FailedAttempts = 0;
        admin.LockedUntil = null;
        admin.SessionStamp = Secrets.NewToken();
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        logger.LogWarning("The administrator account was set up");
    }

    /// <summary>
    /// Signs in with the address, the password and a code from the authenticator app, all three at once. After
    /// <see cref="MaxFailedAttempts"/> wrong attempts in a row signing in is locked for <see cref="LockoutTime"/>.
    /// </summary>
    public async Task<(AdminSignIn Result, AdminSession? Session)> SignInAsync(string? email, string? password, string? code, CancellationToken cancellationToken = default)
    {
        await using var db = portal.Unscoped();
        var admin = Enabled && string.Equals(email?.Trim(), Email, StringComparison.OrdinalIgnoreCase)
            ? await db.Administrators.SingleOrDefaultAsync(a => a.Email == Email, cancellationToken).ConfigureAwait(false)
            : null;
        if (admin is not { SetupCompletedAt: not null })
        {
            // The same work as for a real attempt, so the time an answer takes does not tell whether the address is right.
            hasher.HashPassword(NoUser, string.IsNullOrEmpty(password) ? "-" : password);
            return (AdminSignIn.Failed, null);
        }

        var now = portal.Now;
        if (admin.LockedUntil > now)
        {
            return (AdminSignIn.LockedOut, null);
        }

        var passwordRight = hasher.VerifyHashedPassword(NoUser, admin.PasswordHash, string.IsNullOrEmpty(password) ? "-" : password) != PasswordVerificationResult.Failed
                            && !string.IsNullOrEmpty(password);
        var step = Totp.Verify(keys.UnprotectPortalSecret(admin.TotpSecretProtected), code, now, admin.LastTotpStep);
        if (!passwordRight || step is null)
        {
            admin.FailedAttempts++;
            var locked = admin.FailedAttempts >= MaxFailedAttempts;
            if (locked)
            {
                admin.FailedAttempts = 0;
                admin.LockedUntil = now + LockoutTime;
                logger.LogWarning("Administrator sign-in locked for {Minutes} minutes after {Attempts} wrong attempts", LockoutTime.TotalMinutes, MaxFailedAttempts);
            }

            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return (locked ? AdminSignIn.LockedOut : AdminSignIn.Failed, null);
        }

        admin.FailedAttempts = 0;
        admin.LockedUntil = null;
        admin.LastTotpStep = step.Value;
        admin.LastSignInAt = now;
        if (admin.SessionStamp.Length == 0)
        {
            admin.SessionStamp = Secrets.NewToken();
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        logger.LogInformation("The administrator signed in");
        return (AdminSignIn.Succeeded, new AdminSession(admin.Id, admin.Email, admin.SessionStamp));
    }

    /// <summary>
    /// The session for these values when it still stands: the account exists, is the one in the settings, is set up,
    /// and was not signed out since. Null otherwise.
    /// </summary>
    public async Task<AdminSession?> FindSessionAsync(Guid id, string? stamp, CancellationToken cancellationToken = default)
    {
        if (!Enabled || string.IsNullOrEmpty(stamp))
        {
            return null;
        }

        await using var db = portal.Unscoped();
        var admin = await db.Administrators.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id, cancellationToken).ConfigureAwait(false);
        return admin is { SetupCompletedAt: not null } && admin.Email == Email && Secrets.FixedTimeEquals(admin.SessionStamp, stamp)
            ? new AdminSession(admin.Id, admin.Email, admin.SessionStamp)
            : null;
    }

    /// <summary>Refuses unless <paramref name="adminId"/> is the administrator's set-up account. Every administration call starts here.</summary>
    public async Task RequireAsync(Guid adminId, CancellationToken cancellationToken = default)
    {
        await using var db = portal.Unscoped();
        if (!Enabled || !await db.Administrators.AnyAsync(a => a.Id == adminId && a.Email == Email && a.SetupCompletedAt != null, cancellationToken).ConfigureAwait(false))
        {
            throw PortalException.Forbidden();
        }
    }

    /// <summary>Signs the administrator out everywhere: every session made so far ends.</summary>
    public async Task SignOutAsync(Guid adminId, CancellationToken cancellationToken = default)
    {
        await using var db = portal.Unscoped();
        var stamp = Secrets.NewToken();
        await db.Administrators.Where(a => a.Id == adminId).ExecuteUpdateAsync(s => s.SetProperty(a => a.SessionStamp, stamp), cancellationToken).ConfigureAwait(false);
    }

    private async Task<Administrator> FindOrAddAsync(PortalDbContext db, CancellationToken cancellationToken)
    {
        var admin = await db.Administrators.SingleOrDefaultAsync(a => a.Email == Email, cancellationToken).ConfigureAwait(false);
        if (admin is null)
        {
            admin = new Administrator { Email = Email, CreatedAt = portal.Now };
            db.Administrators.Add(admin);
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                logger.LogInformation("Administrator account made for the address in Portal:AdminEmail");
            }
            catch (DbUpdateException)
            {
                // Another instance of the portal, starting at the same moment, made the account first.
                db.Entry(admin).State = EntityState.Detached;
                admin = await db.Administrators.SingleAsync(a => a.Email == Email, cancellationToken).ConfigureAwait(false);
            }
        }

        return admin;
    }

    // The administration pages may answer on a host name of their own; the link must point there.
    private Uri AdminBase(Uri portalBase)
    {
        var host = (options.Value.AdminHost ?? string.Empty).Trim();
        return host.Length == 0 ? portalBase : new UriBuilder(portalBase) { Host = host }.Uri;
    }

    private bool HasOpenLink(Administrator admin) => admin.SetupTokenHash.Length > 0 && admin.SetupTokenExpiresAt > portal.Now;

    private async Task<Administrator?> FindByTokenAsync(PortalDbContext db, string? token, CancellationToken cancellationToken)
    {
        if (!Enabled || string.IsNullOrWhiteSpace(token) || token.Length > 100)
        {
            return null;
        }

        var hash = Secrets.Hash(token);
        var admin = await db.Administrators.SingleOrDefaultAsync(a => a.SetupTokenHash == hash && a.Email == Email, cancellationToken).ConfigureAwait(false);
        return admin is not null && HasOpenLink(admin) ? admin : null;
    }

    // The authenticator secret that goes with a set-up link follows from the link's token. Nothing is stored until
    // the set-up is finished, so opening a link (a mail scanner does that too) changes nothing, and the page shows
    // the same key again after a wrong code.
    private byte[] SecretOf(string token) => keys.Derive("cantibeam-administrator-totp", token, 20);

    private async Task SendLinkAsync(PortalDbContext db, Administrator admin, Uri portalBase, string language, CancellationToken cancellationToken)
    {
        var token = Secrets.NewToken();
        admin.SetupTokenHash = Secrets.Hash(token);
        admin.SetupTokenExpiresAt = portal.Now + Administrator.SetupLinkLifetime;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await mail.SendAsync(new MailMessage(
                admin.Email,
                PortalText.T(language, "Set up the administrator account of Cantibeam Portal"),
                PortalText.T(language, "This address is the administrator of a Cantibeam Portal. With the button below you choose a password and set up an authenticator app; both are needed to sign in. The link works for one day.\n\nIf the account was set up before, this replaces its password and authenticator app. If you did not ask for this, ignore this e-mail: nothing changes."),
                new Uri(AdminBase(portalBase), "admin/setup?token=" + token),
                PortalText.T(language, "Set up the account")), cancellationToken).ConfigureAwait(false);
            logger.LogInformation("Administrator set-up link mailed");
        }
        catch (Exception ex) when (MailSender.IsDeliveryFailure(ex))
        {
            logger.LogError(ex, "Sending the administrator set-up link failed");
        }
    }
}
