using System.ComponentModel.DataAnnotations;

namespace Cantibeam.Portal.Data.Entities;

/// <summary>
/// A lease on a background job, so that only one instance of the portal runs it at a time when several instances
/// share a database. The instance that holds a lease that has not run out may run the job; another instance takes
/// it over once it has run out (for example because the holder stopped).
/// </summary>
public sealed class JobLease
{
    /// <summary>The job, such as "retention".</summary>
    [Key]
    [MaxLength(64)]
    public string Name { get; set; } = string.Empty;

    /// <summary>The instance that holds the lease (machine, process and a random part).</summary>
    [MaxLength(200)]
    public string Holder { get; set; } = string.Empty;

    /// <summary>Until when the holder may run the job without taking the lease again.</summary>
    public DateTimeOffset ExpiresAt { get; set; }
}

/// <summary>What a <see cref="MailCount"/> counts.</summary>
public enum MailCountKind
{
    /// <summary>An account mail (confirmation, password reset, invitation) to one address.</summary>
    AccountMail,

    /// <summary>A new registration, for the portal as a whole.</summary>
    Registration,

    /// <summary>A mail about a new note to one address.</summary>
    NoteMail,
}

/// <summary>
/// One account mail or registration, kept for a day so that the limits on them hold across every instance of the
/// portal. Addresses are stored only as a SHA-256 hash.
/// </summary>
public sealed class MailCount
{
    /// <summary>How long counts are kept: the longest window a limit looks back.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(1);

    public Guid Id { get; set; } = Guid.NewGuid();

    public MailCountKind Kind { get; set; }

    /// <summary>For account mails, the hash of the address; empty for registrations.</summary>
    [MaxLength(64)]
    public string Key { get; set; } = string.Empty;

    public DateTimeOffset At { get; set; }
}
