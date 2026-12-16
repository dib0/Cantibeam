using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;

namespace Cantibeam.Portal.Data.Entities;

/// <summary>
/// A person with an account. Every account belongs to exactly one organisation; removing someone from the
/// organisation deletes the account.
/// </summary>
public sealed class PortalUser : IdentityUser<Guid>
{
    public PortalUser()
    {
        Id = Guid.NewGuid();
        SecurityStamp = Guid.NewGuid().ToString("N");
    }

    public Guid OrganisationId { get; set; }

    public Organisation? Organisation { get; set; }

    [MaxLength(200)]
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>The user's own language; null follows the organisation's.</summary>
    [MaxLength(10)]
    public string? Language { get; set; }

    /// <summary>Owners manage the organisation. An organisation always keeps at least one.</summary>
    public bool IsOwner { get; set; }

    /// <summary>True when an owner allowed this member to link a Cantibeam app (owners always may).</summary>
    public bool CanLinkApps { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>True when the user asked for no e-mail about new notes (to them, or about schedules they work on).</summary>
    public bool NoNoteMails { get; set; }

    /// <summary>True when the user may link a Cantibeam app to the organisation.</summary>
    public bool MayLinkApps => IsOwner || CanLinkApps;
}
