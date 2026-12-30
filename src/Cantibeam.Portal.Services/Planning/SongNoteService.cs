using Cantibeam.Portal.Data;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Cantibeam.Portal.Services.Planning;

/// <summary>
/// A member's own notes with the songs of the library ("repeat the bridge twice", "I start on the fifth"). Kept on
/// the portal so they are there on every phone of the member; nobody else reads them.
/// </summary>
public sealed class SongNoteService(PortalDb portal)
{
    /// <summary>The member's note with a song; empty when there is none.</summary>
    public async Task<string> GetAsync(Guid userId, Guid songId, CancellationToken cancellationToken = default) =>
        (await GetAsync(userId, [songId], cancellationToken).ConfigureAwait(false)).GetValueOrDefault(songId, string.Empty);

    /// <summary>The member's notes with these songs, by song; songs without a note are left out.</summary>
    public async Task<IReadOnlyDictionary<Guid, string>> GetAsync(Guid userId, IReadOnlyCollection<Guid> songIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(songIds);
        if (songIds.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var ids = songIds.Distinct().ToList();
        return await db.SongNotes.AsNoTracking().Where(n => n.UserId == userId && ids.Contains(n.SongId))
            .ToDictionaryAsync(n => n.SongId, n => n.Text, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Keeps the member's note with a song of the library; an empty text removes it. Returns the note as kept.</summary>
    public async Task<string> SaveAsync(Guid userId, Guid songId, string? text, CancellationToken cancellationToken = default)
    {
        var note = (text ?? string.Empty).ReplaceLineEndings("\n").Trim();
        if (note.Length > 2000)
        {
            throw PortalException.Invalid("Keep your note under 2000 characters.");
        }

        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var kept = await db.SongNotes.SingleOrDefaultAsync(n => n.UserId == userId && n.SongId == songId, cancellationToken).ConfigureAwait(false);
        if (note.Length == 0)
        {
            if (kept is not null)
            {
                db.SongNotes.Remove(kept);
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }

            return string.Empty;
        }

        if (kept is null)
        {
            if (!await db.Songs.AnyAsync(s => s.Id == songId && !s.Deleted, cancellationToken).ConfigureAwait(false))
            {
                throw PortalException.NotFound();
            }

            kept = new SongNote { OrganisationId = db.CurrentOrganisationId, UserId = userId, SongId = songId };
            db.SongNotes.Add(kept);
        }

        (kept.Text, kept.Modified) = (note, portal.Now);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return note;
    }

    private async Task<PortalDbContext> MemberDbAsync(Guid userId, CancellationToken cancellationToken) =>
        (await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false)).Db;
}
