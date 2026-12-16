using Cantibeam.Portal.Data;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Cantibeam.Portal.Services.Planning;

/// <summary>A note as shown to its author or recipient.</summary>
public sealed record NoteView(
    Guid Id, Guid AuthorId, string AuthorName, Guid RecipientId, string RecipientName, Guid? ScheduleId, string? ScheduleTitle,
    string Text, DateTimeOffset CreatedAt, bool IsRead, bool SentByMe, bool ToMe);

/// <summary>Notes members leave for each other, or for themselves, optionally about a schedule.</summary>
public sealed class NoteService(PortalDb portal)
{
    // Notes about a schedule in the trash stay out of sight until it is restored (or go with it).
    private static IQueryable<Note> Visible(PortalDbContext db) =>
        db.Notes.Where(n => n.ScheduleId == null || db.Schedules.Any(s => s.Id == n.ScheduleId));

    /// <summary>
    /// The notes the user wrote or received, newest first; with <paramref name="scheduleId"/>, only notes about
    /// that schedule.
    /// </summary>
    public async Task<IReadOnlyList<NoteView>> ListAsync(Guid userId, Guid? scheduleId = null, CancellationToken cancellationToken = default)
    {
        var (db, _) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            var query = Visible(db).AsNoTracking().Where(n => n.AuthorId == userId || n.RecipientId == userId);
            if (scheduleId is { } id)
            {
                query = query.Where(n => n.ScheduleId == id);
            }

            var notes = await query.OrderByDescending(n => n.CreatedAt).Take(500).ToListAsync(cancellationToken).ConfigureAwait(false);
            var people = notes.SelectMany(n => new[] { n.AuthorId, n.RecipientId }).Distinct().ToList();
            var names = await db.Users.AsNoTracking().Where(u => people.Contains(u.Id) && u.OrganisationId == db.CurrentOrganisationId)
                .ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancellationToken).ConfigureAwait(false);
            var scheduleIds = notes.Where(n => n.ScheduleId is not null).Select(n => n.ScheduleId!.Value).Distinct().ToList();
            var titles = await db.Schedules.AsNoTracking().Where(s => scheduleIds.Contains(s.Id))
                .ToDictionaryAsync(s => s.Id, s => $"{s.Date:yyyy-MM-dd} {s.Title}", cancellationToken).ConfigureAwait(false);
            return [.. notes.Select(n => new NoteView(
                n.Id, n.AuthorId, names.GetValueOrDefault(n.AuthorId) ?? string.Empty, n.RecipientId, names.GetValueOrDefault(n.RecipientId) ?? string.Empty,
                n.ScheduleId, n.ScheduleId is { } s ? titles.GetValueOrDefault(s) : null, n.Text, n.CreatedAt, n.ReadAt is not null,
                n.AuthorId == userId, n.RecipientId == userId))];
        }
    }

    /// <summary>How many notes to the user are unread.</summary>
    public async Task<int> UnreadCountAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var (db, _) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            return await Visible(db).CountAsync(n => n.RecipientId == userId && n.ReadAt == null, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Writes a note to a member of the organisation (or to oneself). Returns its id.</summary>
    public async Task<Guid> SendAsync(Guid userId, Guid recipientId, string text, Guid? scheduleId, CancellationToken cancellationToken = default)
    {
        var body = text?.Trim() ?? string.Empty;
        if (body.Length == 0)
        {
            throw PortalException.Invalid("Write something in the note.");
        }

        if (body.Length > Note.MaxLength)
        {
            throw PortalException.Invalid("Use at most {0} characters.", Note.MaxLength);
        }

        var (db, user) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            if (!await db.Users.AnyAsync(u => u.Id == recipientId && u.OrganisationId == user.OrganisationId, cancellationToken).ConfigureAwait(false))
            {
                throw PortalException.NotFound();
            }

            if (scheduleId is { } id && !await db.Schedules.AnyAsync(s => s.Id == id, cancellationToken).ConfigureAwait(false))
            {
                throw PortalException.NotFound();
            }

            var note = new Note
            {
                OrganisationId = user.OrganisationId,
                AuthorId = userId,
                RecipientId = recipientId,
                ScheduleId = scheduleId,
                Text = body,
                CreatedAt = portal.Now,
                // A note to oneself needs no "unread" mark.
                ReadAt = recipientId == userId ? portal.Now : null,
            };
            db.Notes.Add(note);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return note.Id;
        }
    }

    /// <summary>Marks a note to the user as read.</summary>
    public async Task MarkReadAsync(Guid userId, Guid noteId, CancellationToken cancellationToken = default)
    {
        var (db, _) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            await db.Notes.Where(n => n.Id == noteId && n.RecipientId == userId && n.ReadAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, portal.Now), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Deletes a note the user wrote or received.</summary>
    public async Task DeleteAsync(Guid userId, Guid noteId, CancellationToken cancellationToken = default)
    {
        var (db, _) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            var deleted = await db.Notes.Where(n => n.Id == noteId && (n.AuthorId == userId || n.RecipientId == userId))
                .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            if (deleted == 0)
            {
                throw PortalException.NotFound();
            }
        }
    }
}
