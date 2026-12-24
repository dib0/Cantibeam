using System.ComponentModel.DataAnnotations;

namespace Cantibeam.Portal.Data.Entities;

/// <summary>What an <see cref="AuditEntry"/> records.</summary>
public enum AuditAction
{
    OrganisationRegistered,
    SettingsChanged,
    AiServiceChanged,
    AssistantsTurnedOn,
    AssistantsTurnedOff,
    DeletionRequested,
    DeletionCancelled,
    MemberInvited,
    InvitationWithdrawn,
    MemberJoined,
    MemberRemoved,
    OwnerRightsGiven,
    OwnerRightsTaken,
    AppLinkingAllowed,
    AppLinkingTakenAway,
    AppLinked,
    AppUnlinked,
    AppLinkRevokedForSafety,
    ScheduleDeleted,
    ScheduleRestored,
    SignedIn,
    LockedOut,
    PasswordChanged,
    TwoStepTurnedOn,
    TwoStepTurnedOff,
    OrganisationRenamed,
    OrganisationBlocked,
    OrganisationUnblocked,
    EmailChangedByAdministrator,
    PasswordResetSentByAdministrator,
    TwoStepRemovedByAdministrator,
    LockoutLifted,
}

/// <summary>
/// One security-relevant event in an organisation: who did what, and to what. Owners see the recent ones; they are
/// kept for <see cref="Lifetime"/>.
/// </summary>
public sealed class AuditEntry : IOrganisationOwned
{
    /// <summary>How long entries are kept.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(365);

    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid OrganisationId { get; set; }

    public DateTimeOffset At { get; set; }

    /// <summary>
    /// The person who acted; null for the portal itself (such as revoking a leaked link) and for the portal's
    /// administrator, who is not a member.
    /// </summary>
    public Guid? ActorId { get; set; }

    /// <summary>The person's name at the time, so the entry still reads well after they are removed.</summary>
    [MaxLength(200)]
    public string ActorName { get; set; } = string.Empty;

    public AuditAction Action { get; set; }

    /// <summary>What the action was about: an e-mail address, a device, a schedule title; may be empty.</summary>
    [MaxLength(300)]
    public string Subject { get; set; } = string.Empty;
}
