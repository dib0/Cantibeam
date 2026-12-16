using Cantibeam.Portal.Data;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Cantibeam.Portal.Services.Security;

/// <summary>An event in the organisation's activity log, as owners see it.</summary>
public sealed record AuditView(DateTimeOffset At, string ActorName, AuditAction Action, string Subject);

/// <summary>
/// The activity log of an organisation: sign-ins, lockouts, changes to accounts, members, linked apps and settings,
/// and deleted schedules. Owners read it to see who did what, for example to notice a stolen account. Each entry is
/// also written to the server log.
/// </summary>
public sealed class AuditLog(PortalDb portal, ILogger<AuditLog> logger)
{
    /// <summary>The most entries an owner sees, newest first.</summary>
    public const int Shown = 200;

    /// <summary>
    /// Adds an entry to <paramref name="db"/>; it is saved with the caller's next SaveChanges, so it is only kept
    /// when the action itself is.
    /// </summary>
    public void Add(PortalDbContext db, Guid organisationId, PortalUser? actor, AuditAction action, string? subject = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        var entry = new AuditEntry
        {
            OrganisationId = organisationId,
            At = portal.Now,
            ActorId = actor?.Id,
            ActorName = Limit(actor?.DisplayName, 200),
            Action = action,
            Subject = Limit(subject, 300),
        };
        db.AuditEntries.Add(entry);
        logger.LogInformation("Audit {Organisation}: {Action} by {Actor}", organisationId, action, entry.ActorId);
    }

    /// <summary>Records an action of the user <paramref name="userId"/> in their organisation and saves it at once.</summary>
    public async Task RecordAsync(Guid userId, AuditAction action, string? subject = null, CancellationToken cancellationToken = default)
    {
        await using var db = portal.Unscoped();
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return; // the account was removed meanwhile: there is no organisation to tell
        }

        Add(db, user.OrganisationId, user, action, subject);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Records that the account <paramref name="userId"/> is locked out, once per lockout: every further attempt
    /// during the same lockout would otherwise add another entry.
    /// </summary>
    public async Task RecordLockoutAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await using var db = portal.Unscoped();
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId, cancellationToken).ConfigureAwait(false);
        if (user?.LockoutEnd is not { } end)
        {
            return;
        }

        var until = end.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", System.Globalization.CultureInfo.InvariantCulture);
        if (await db.AuditEntries.IgnoreQueryFilters().AnyAsync(e => e.ActorId == userId && e.Action == AuditAction.LockedOut && e.Subject == until, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        Add(db, user.OrganisationId, user, AuditAction.LockedOut, until);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The newest entries of the user's organisation (owners only).</summary>
    public async Task<IReadOnlyList<AuditView>> ListAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var (db, _) = await portal.OpenForMemberAsync(userId, ownerOnly: true, cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            var entries = await db.AuditEntries.AsNoTracking().OrderByDescending(e => e.At).Take(Shown).ToListAsync(cancellationToken).ConfigureAwait(false);
            return [.. entries.Select(e => new AuditView(e.At, e.ActorName, e.Action, e.Subject))];
        }
    }

    /// <summary>Deletes entries older than <see cref="AuditEntry.Lifetime"/>, in every organisation.</summary>
    public async Task<int> PurgeAsync(CancellationToken cancellationToken = default)
    {
        await using var db = portal.Unscoped();
        var before = portal.Now - AuditEntry.Lifetime;
        return await db.AuditEntries.IgnoreQueryFilters().Where(e => e.At < before).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The English text for an action, the key of its translation.</summary>
    public static string Describe(AuditAction action) => action switch
    {
        AuditAction.OrganisationRegistered => "Registered the organisation",
        AuditAction.SettingsChanged => "Changed the settings",
        AuditAction.AiServiceChanged => "Changed the AI service",
        AuditAction.AssistantsTurnedOn => "Turned on AI assistants",
        AuditAction.AssistantsTurnedOff => "Turned off AI assistants",
        AuditAction.DeletionRequested => "Asked to delete the organisation",
        AuditAction.DeletionCancelled => "Restored the organisation",
        AuditAction.MemberInvited => "Invited a member",
        AuditAction.InvitationWithdrawn => "Withdrew an invitation",
        AuditAction.MemberJoined => "Joined the organisation",
        AuditAction.MemberRemoved => "Removed a member",
        AuditAction.OwnerRightsGiven => "Made someone owner",
        AuditAction.OwnerRightsTaken => "Made an owner a member again",
        AuditAction.AppLinkingAllowed => "Allowed someone to link apps",
        AuditAction.AppLinkingTakenAway => "Stopped someone linking apps",
        AuditAction.AppLinked => "Linked an app",
        AuditAction.AppUnlinked => "Unlinked an app",
        AuditAction.AppLinkRevokedForSafety => "Revoked an app link: its key was used twice",
        AuditAction.ScheduleDeleted => "Deleted a schedule",
        AuditAction.ScheduleRestored => "Restored a deleted schedule",
        AuditAction.SignedIn => "Signed in",
        AuditAction.LockedOut => "Locked out after too many attempts",
        AuditAction.PasswordChanged => "Changed their password",
        AuditAction.TwoStepTurnedOn => "Turned on two-step verification",
        AuditAction.TwoStepTurnedOff => "Turned off two-step verification",
        _ => action.ToString(),
    };

    private static string Limit(string? text, int length)
    {
        var value = text?.Trim() ?? string.Empty;
        return value.Length <= length ? value : value[..length];
    }
}
