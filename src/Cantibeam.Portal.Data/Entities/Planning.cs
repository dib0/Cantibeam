using System.ComponentModel.DataAnnotations;
using Cantibeam.Sync.Contracts;

namespace Cantibeam.Portal.Data.Entities;

/// <summary>An order of service planned together on the portal.</summary>
public sealed class PortalSchedule : IOrganisationOwned
{
    /// <summary>How long an edit lock lasts without being renewed.</summary>
    public static readonly TimeSpan LockLifetime = TimeSpan.FromMinutes(2);

    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid OrganisationId { get; set; }

    /// <summary>The day of the service.</summary>
    public DateOnly Date { get; set; }

    [MaxLength(200)]
    public string Title { get; set; } = string.Empty;

    public ScheduleStatus Status { get; set; } = ScheduleStatus.Draft;

    /// <summary>The items, in the desktop schedule format; media paths are <c>portal-file:&lt;id&gt;</c>.</summary>
    public string ItemsJson { get; set; } = """{"version":1,"items":[]}""";

    /// <summary>The number of items, kept for lists.</summary>
    public int ItemCount { get; set; }

    public Guid CreatedById { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public Guid ModifiedById { get; set; }

    public DateTimeOffset Modified { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>The user editing the schedule, while <see cref="LockedUntil"/> is in the future.</summary>
    public Guid? LockedById { get; set; }

    public DateTimeOffset? LockedUntil { get; set; }

    /// <summary>Raised at every save and at every change of the edit lock; a save based on an older version is refused.</summary>
    [ConcurrencyCheck]
    public int Version { get; set; }

    /// <summary>
    /// Raised only when the date, title, status or items change: what the apps remember of a schedule they opened.
    /// Taking or renewing the edit lock does not raise it, so someone who only looked at the schedule on the portal
    /// does not make an app's copy count as out of date.
    /// </summary>
    public int Revision { get; set; }

    /// <summary>
    /// The read-only share link: above zero the schedule is shared, and the link is made from this number, so a new
    /// number makes a new link. Stopping makes it negative, so sharing again never revives an old link.
    /// </summary>
    public int ShareVersion { get; set; }

    /// <summary>
    /// When the schedule was deleted; it then waits in the trash (hidden from every ordinary query) until it is
    /// restored or purged. Null for a schedule in use.
    /// </summary>
    public DateTimeOffset? DeletedAt { get; set; }

    /// <summary>Who deleted it, while it is in the trash.</summary>
    public Guid? DeletedById { get; set; }

    /// <summary>True when someone holds the edit lock at <paramref name="now"/>.</summary>
    public bool IsLocked(DateTimeOffset now) => LockedById is not null && LockedUntil > now;
}

/// <summary>A note from one member to another, or to themselves; optionally about a schedule.</summary>
public sealed class Note : IOrganisationOwned
{
    /// <summary>The longest note accepted.</summary>
    public const int MaxLength = 4000;

    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid OrganisationId { get; set; }

    public Guid AuthorId { get; set; }

    public Guid RecipientId { get; set; }

    /// <summary>The schedule the note is about, if any; the note is deleted with it.</summary>
    public Guid? ScheduleId { get; set; }

    [MaxLength(MaxLength)]
    public string Text { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? ReadAt { get; set; }
}

/// <summary>
/// The usual order of a service, to start new schedules from: items without media (songs, Bible passages, texts,
/// countdowns), stored the way schedules store theirs.
/// </summary>
public sealed class ScheduleTemplate : IOrganisationOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid OrganisationId { get; set; }

    [MaxLength(200)]
    public string Name { get; set; } = string.Empty;

    public string ItemsJson { get; set; } = """{"version":1,"items":[]}""";

    public int ItemCount { get; set; }

    public Guid ModifiedById { get; set; }

    public DateTimeOffset Modified { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>A note on a schedule itself, for everyone who plans it, rather than for one person.</summary>
public sealed class ScheduleComment : IOrganisationOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid OrganisationId { get; set; }

    public Guid ScheduleId { get; set; }

    public Guid AuthorId { get; set; }

    [MaxLength(Note.MaxLength)]
    public string Text { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>A task in one service, such as worship leader or sound, and who does it.</summary>
public sealed class ScheduleRole : IOrganisationOwned
{
    public const int MaxLength = 100;

    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid OrganisationId { get; set; }

    public Guid ScheduleId { get; set; }

    /// <summary>The task, as the organisation names it ("Worship leader").</summary>
    [MaxLength(MaxLength)]
    public string Role { get; set; } = string.Empty;

    /// <summary>The member doing it; null for someone without an account.</summary>
    public Guid? UserId { get; set; }

    /// <summary>The name of who does it: the member's name when assigned, or someone without an account.</summary>
    [MaxLength(MaxLength)]
    public string PersonName { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>What the member said to the task; only a member answers.</summary>
    public RoleAnswer Answer { get; set; }

    public DateTimeOffset? AnsweredAt { get; set; }
}

/// <summary>What a member said to a task they were given.</summary>
public enum RoleAnswer
{
    /// <summary>Nothing yet.</summary>
    None,

    /// <summary>"I will do it."</summary>
    Accepted,

    /// <summary>"I cannot."</summary>
    Declined,
}

/// <summary>Days on which a member cannot take a task, both days included.</summary>
public sealed class Unavailability : IOrganisationOwned
{
    public const int MaxReasonLength = 200;

    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid OrganisationId { get; set; }

    public Guid UserId { get; set; }

    public DateOnly From { get; set; }

    public DateOnly To { get; set; }

    /// <summary>Why, in the member's own words; may be empty.</summary>
    [MaxLength(MaxReasonLength)]
    public string Reason { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>A member's own note with a song of the library ("repeat the bridge twice"); nobody else reads it.</summary>
public sealed class SongNote : IOrganisationOwned
{
    public const int MaxLength = 2000;

    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid OrganisationId { get; set; }

    public Guid UserId { get; set; }

    /// <summary>The library song.</summary>
    public Guid SongId { get; set; }

    [MaxLength(MaxLength)]
    public string Text { get; set; } = string.Empty;

    public DateTimeOffset Modified { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>A song of the library that a member proposes for a service, until a planner adds it or sets it aside.</summary>
public sealed class SongProposal : IOrganisationOwned
{
    public const int MaxNoteLength = 300;

    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid OrganisationId { get; set; }

    public Guid ScheduleId { get; set; }

    /// <summary>Who proposed it.</summary>
    public Guid UserId { get; set; }

    /// <summary>The library song.</summary>
    public Guid SongId { get; set; }

    /// <summary>Why, or where in the service; may be empty.</summary>
    [MaxLength(MaxNoteLength)]
    public string Note { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
