using Cantibeam.Portal.Data;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Mail;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Cantibeam.Portal.Services.Planning;

/// <summary>A note as shown to its author or recipient.</summary>
public sealed record NoteView(
    Guid Id, Guid AuthorId, string AuthorName, Guid RecipientId, string RecipientName, Guid? ScheduleId, string? ScheduleTitle,
    string Text, DateTimeOffset CreatedAt, bool IsRead, bool SentByMe, bool ToMe);

/// <summary>A note on a schedule, for everyone who plans it.</summary>
public sealed record CommentView(Guid Id, Guid AuthorId, string AuthorName, string Text, DateTimeOffset CreatedAt, bool Mine);

/// <summary>
/// Notes members leave for each other, or for themselves, optionally about a schedule; and notes on a schedule
/// itself, for everyone who plans it. New notes are e-mailed to the people they concern, unless they turned that off.
/// </summary>
public sealed class NoteService(PortalDb portal, IMailSender mail, MailThrottle throttle, ILogger<NoteService> logger)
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

    /// <summary>
    /// Writes a note to a member of the organisation (or to oneself) and e-mails it to them, with
    /// <paramref name="link"/> to the notes page when given. Returns its id.
    /// </summary>
    public async Task<Guid> SendAsync(Guid userId, Guid recipientId, string text, Guid? scheduleId, CancellationToken cancellationToken = default, Uri? link = null)
    {
        var body = NoteText(text);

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
            if (recipientId != userId)
            {
                await MailAsync(db, user, [recipientId], body, link, null, cancellationToken).ConfigureAwait(false);
            }

            return note.Id;
        }
    }

    /// <summary>The notes on a schedule, oldest first, for every member to read.</summary>
    public async Task<IReadOnlyList<CommentView>> ListCommentsAsync(Guid userId, Guid scheduleId, CancellationToken cancellationToken = default)
    {
        var (db, _) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            if (!await db.Schedules.AnyAsync(s => s.Id == scheduleId, cancellationToken).ConfigureAwait(false))
            {
                throw PortalException.NotFound();
            }

            var comments = await db.ScheduleComments.AsNoTracking().Where(c => c.ScheduleId == scheduleId).OrderBy(c => c.CreatedAt).Take(500)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            var authors = comments.Select(c => c.AuthorId).Distinct().ToList();
            var names = await db.Users.AsNoTracking().Where(u => authors.Contains(u.Id) && u.OrganisationId == db.CurrentOrganisationId)
                .ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancellationToken).ConfigureAwait(false);
            return [.. comments.Select(c => new CommentView(c.Id, c.AuthorId, names.GetValueOrDefault(c.AuthorId) ?? string.Empty, c.Text, c.CreatedAt, c.AuthorId == userId))];
        }
    }

    /// <summary>
    /// Writes a note on a schedule and e-mails it to the people who work on it: whoever created it, last changed it
    /// or wrote a note on it before, except the writer. <paramref name="link"/> opens the schedule. Returns its id.
    /// </summary>
    public async Task<Guid> CommentAsync(Guid userId, Guid scheduleId, string text, CancellationToken cancellationToken = default, Uri? link = null)
    {
        var body = NoteText(text);
        var (db, user) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            var schedule = await db.Schedules.AsNoTracking().SingleOrDefaultAsync(s => s.Id == scheduleId, cancellationToken).ConfigureAwait(false)
                           ?? throw PortalException.NotFound();
            var people = await db.ScheduleComments.Where(c => c.ScheduleId == scheduleId).Select(c => c.AuthorId).Distinct()
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            people.AddRange([schedule.CreatedById, schedule.ModifiedById]);
            var comment = new ScheduleComment { OrganisationId = user.OrganisationId, ScheduleId = scheduleId, AuthorId = userId, Text = body, CreatedAt = portal.Now };
            db.ScheduleComments.Add(comment);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await MailAsync(db, user, [.. people.Distinct().Where(p => p != userId)], body, link, $"{schedule.Date:yyyy-MM-dd} {schedule.Title}", cancellationToken).ConfigureAwait(false);
            return comment.Id;
        }
    }

    /// <summary>Deletes a note on a schedule: its writer may, and owners may.</summary>
    public async Task DeleteCommentAsync(Guid userId, Guid commentId, CancellationToken cancellationToken = default)
    {
        var (db, user) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            var deleted = await db.ScheduleComments.Where(c => c.Id == commentId && (c.AuthorId == userId || user.IsOwner))
                .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            if (deleted == 0)
            {
                throw PortalException.NotFound();
            }
        }
    }

    private static string NoteText(string? text)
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

        return body;
    }

    // E-mails a new note to members who did not turn such mails off, each in their own language. A note is never
    // lost when mail fails or an address had enough mail today: it waits on the portal.
    private async Task MailAsync(PortalDbContext db, PortalUser author, IReadOnlyCollection<Guid> recipients, string text, Uri? link, string? schedule, CancellationToken cancellationToken)
    {
        if (recipients.Count == 0)
        {
            return;
        }

        var organisation = await db.Organisations.AsNoTracking().SingleAsync(o => o.Id == author.OrganisationId, cancellationToken).ConfigureAwait(false);
        var people = await db.Users.AsNoTracking()
            .Where(u => recipients.Contains(u.Id) && u.OrganisationId == author.OrganisationId && !u.NoNoteMails && u.Email != null && u.EmailConfirmed)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var person in people)
        {
            if (!await throttle.TryNoteMailAsync(person.Email!, cancellationToken).ConfigureAwait(false))
            {
                continue;
            }

            var language = PortalText.Normalise(person.Language ?? organisation.Language);
            var subject = schedule is null
                ? PortalText.FIn(language, "{0} wrote you a note", author.DisplayName)
                : PortalText.FIn(language, "{0} wrote a note on {1}", author.DisplayName, schedule);
            var body = text + "\n\n" + PortalText.T(language, "You get this e-mail from Cantibeam Portal. To stop these e-mails, turn them off under Profile.");
            try
            {
                await mail.SendAsync(new MailMessage(person.Email!, subject, body, link,
                    schedule is null ? PortalText.T(language, "Open your notes") : PortalText.T(language, "Open the schedule")), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (MailSender.IsDeliveryFailure(ex))
            {
                logger.LogWarning(ex, "Sending a note e-mail failed");
            }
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
