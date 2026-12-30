using Cantibeam.Portal.Data;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Cantibeam.Portal.Services.Planning;

/// <summary>A song a member proposes for a service.</summary>
/// <param name="Reference">Song book and number ("Opwekking 733"), or empty.</param>
/// <param name="Mine">True when the user proposed it.</param>
public sealed record ProposalView(Guid Id, Guid SongId, string Title, string Author, string Reference, string ProposedBy, string Note, DateTimeOffset CreatedAt, bool Mine);

/// <summary>
/// Songs of the library that members propose for a service. A proposal changes nothing in the schedule, so it needs
/// no edit lock; whoever plans the service adds the song (the proposal then goes) or sets the proposal aside.
/// </summary>
public sealed class ProposalService(PortalDb portal)
{
    /// <summary>The most proposals one service holds.</summary>
    public const int MaxProposals = 20;

    /// <summary>The proposals for a service, oldest first. A proposal whose song left the library is not shown.</summary>
    public async Task<IReadOnlyList<ProposalView>> ListAsync(Guid userId, Guid scheduleId, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        await RequireScheduleAsync(db, scheduleId, cancellationToken).ConfigureAwait(false);
        var proposals = await db.SongProposals.AsNoTracking().Where(p => p.ScheduleId == scheduleId).OrderBy(p => p.CreatedAt).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (proposals.Count == 0)
        {
            return [];
        }

        var songIds = proposals.Select(p => p.SongId).Distinct().ToList();
        var songs = await db.Songs.AsNoTracking().Where(s => songIds.Contains(s.Id) && !s.Deleted)
            .Select(s => new { s.Id, s.Title, s.Author, s.SongBook, s.SongNumber }).ToDictionaryAsync(s => s.Id, cancellationToken).ConfigureAwait(false);
        var userIds = proposals.Select(p => p.UserId).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id) && u.OrganisationId == db.CurrentOrganisationId)
            .ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancellationToken).ConfigureAwait(false);
        return [.. proposals.Where(p => songs.ContainsKey(p.SongId)).Select(p =>
        {
            var song = songs[p.SongId];
            return new ProposalView(p.Id, p.SongId, song.Title, song.Author, $"{song.SongBook} {song.SongNumber}".Trim(),
                names.GetValueOrDefault(p.UserId, string.Empty), p.Note, p.CreatedAt, p.UserId == userId);
        })];
    }

    /// <summary>Proposes a song of the library for a service, with a few words on why or where. Returns the proposal's id.</summary>
    public async Task<Guid> ProposeAsync(Guid userId, Guid scheduleId, Guid songId, string? note, CancellationToken cancellationToken = default)
    {
        var words = (note ?? string.Empty).ReplaceLineEndings(" ").Trim();
        if (words.Length > 300)
        {
            throw PortalException.Invalid("Keep the note with your proposal under 300 characters.");
        }

        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        await RequireScheduleAsync(db, scheduleId, cancellationToken).ConfigureAwait(false);
        if (!await db.Songs.AnyAsync(s => s.Id == songId && !s.Deleted, cancellationToken).ConfigureAwait(false))
        {
            throw PortalException.NotFound();
        }

        if (await db.SongProposals.AnyAsync(p => p.ScheduleId == scheduleId && p.SongId == songId, cancellationToken).ConfigureAwait(false))
        {
            throw PortalException.Invalid("This song is proposed for this service already.");
        }

        if (await db.SongProposals.CountAsync(p => p.ScheduleId == scheduleId, cancellationToken).ConfigureAwait(false) >= MaxProposals)
        {
            throw PortalException.Invalid("A service holds at most {0} proposals.", MaxProposals);
        }

        var added = new SongProposal { OrganisationId = db.CurrentOrganisationId, ScheduleId = scheduleId, UserId = userId, SongId = songId, Note = words, CreatedAt = portal.Now };
        db.SongProposals.Add(added);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return added.Id;
    }

    /// <summary>The proposal's service and song; for whoever adds the song to the schedule.</summary>
    public async Task<(Guid ScheduleId, Guid SongId)> FindAsync(Guid userId, Guid proposalId, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var found = await db.SongProposals.AsNoTracking().Where(p => p.Id == proposalId).Select(p => new { p.ScheduleId, p.SongId })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false) ?? throw PortalException.NotFound();
        return (found.ScheduleId, found.SongId);
    }

    /// <summary>Takes a proposal away: it was added to the schedule, or set aside. Any member who plans may.</summary>
    public async Task RemoveAsync(Guid userId, Guid proposalId, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        if (await db.SongProposals.Where(p => p.Id == proposalId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false) == 0)
        {
            throw PortalException.NotFound();
        }
    }

    private async Task<PortalDbContext> MemberDbAsync(Guid userId, CancellationToken cancellationToken) =>
        (await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false)).Db;

    private static async Task RequireScheduleAsync(PortalDbContext db, Guid scheduleId, CancellationToken cancellationToken)
    {
        if (!await db.Schedules.AnyAsync(s => s.Id == scheduleId, cancellationToken).ConfigureAwait(false))
        {
            throw PortalException.NotFound();
        }
    }
}
