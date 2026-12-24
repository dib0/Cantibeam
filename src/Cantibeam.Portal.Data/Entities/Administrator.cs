using System.ComponentModel.DataAnnotations;

namespace Cantibeam.Portal.Data.Entities;

/// <summary>
/// The person who runs the portal. Not a member of any organisation, and not a <see cref="PortalUser"/>: the
/// account only opens the administration pages. There is one, the address in the portal's settings; an account with
/// another address is removed when the portal starts.
/// </summary>
public sealed class Administrator
{
    /// <summary>How long a set-up link works.</summary>
    public static readonly TimeSpan SetupLinkLifetime = TimeSpan.FromDays(1);

    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>The address, trimmed and in lower case.</summary>
    [MaxLength(256)]
    public string Email { get; set; } = string.Empty;

    /// <summary>Empty until the account is set up.</summary>
    [MaxLength(500)]
    public string PasswordHash { get; set; } = string.Empty;

    /// <summary>The secret of the authenticator app, encrypted with the portal's master key.</summary>
    [MaxLength(256)]
    public byte[] TotpSecretProtected { get; set; } = [];

    /// <summary>When the password and authenticator app were set; null until then, and signing in is refused.</summary>
    public DateTimeOffset? SetupCompletedAt { get; set; }

    /// <summary>The hash of the token in the set-up link last mailed; empty when none is open.</summary>
    [MaxLength(64)]
    public string SetupTokenHash { get; set; } = string.Empty;

    public DateTimeOffset? SetupTokenExpiresAt { get; set; }

    /// <summary>Wrong sign-in attempts in a row.</summary>
    public int FailedAttempts { get; set; }

    /// <summary>Signing in is refused until this time, after too many wrong attempts.</summary>
    public DateTimeOffset? LockedUntil { get; set; }

    /// <summary>The time step of the last authenticator code accepted, so a code works once.</summary>
    public long LastTotpStep { get; set; }

    /// <summary>Part of every session; a new value ends the sessions made with the old one.</summary>
    [MaxLength(64)]
    public string SessionStamp { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? LastSignInAt { get; set; }
}
