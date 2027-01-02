using Cantibeam.Portal.Data;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Library;
using Cantibeam.Portal.Services.Planning;
using Cantibeam.Portal.Services.Storage;
using Cantibeam.Sync.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Cantibeam.Portal.Services.Sync;

/// <summary>
/// The portal side of the sync API for linked apps. Every change gets the next number of the organisation's
/// change counter; an app asks for the changes after the number it last saw (its cursor), so it never misses
/// one and clocks do not matter. When the same song changed on both sides, the later change wins.
/// </summary>
public sealed class SyncService(PortalDb portal, OrganisationFiles files, ScheduleService schedules)
{
    /// <summary>Applies an app's song changes and returns the portal's changes after its cursor.</summary>
    public async Task<SongSyncResponse> SyncSongsAsync(AppPrincipal app, SongSyncRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(request);
        var changed = (request.Changed ?? []).Where(s => s is not null && s.SyncId != Guid.Empty).Take(SyncApi.PageSize).ToList();
        var deleted = (request.Deleted ?? []).Where(d => d is not null && d.SyncId != Guid.Empty).Take(SyncApi.PageSize).ToList();
        var written = new HashSet<Guid>();
        await portal.RetryOnConflictAsync(app.OrganisationId, async db =>
        {
            written.Clear();
            var organisation = await LivingOrganisationAsync(db, cancellationToken).ConfigureAwait(false);
            var ids = changed.Select(s => s.SyncId).Concat(deleted.Select(d => d.SyncId)).Distinct().ToList();
            // Songs are keyed per organisation, so the same id in another organisation is another song.
            var existing = await db.Songs.Where(s => ids.Contains(s.Id)).ToDictionaryAsync(s => s.Id, cancellationToken).ConfigureAwait(false);
            foreach (var dto in changed)
            {
                if (existing.TryGetValue(dto.SyncId, out var record))
                {
                    if (record.Modified >= dto.Modified)
                    {
                        continue;
                    }
                }
                else
                {
                    record = new LibrarySong { Id = dto.SyncId, OrganisationId = organisation.Id };
                    db.Songs.Add(record);
                    existing[dto.SyncId] = record;
                }

                var song = dto.ToSong();
                if (dto.SongBook is null && dto.SongNumber is null)
                {
                    // An older app that does not know book and number keeps what the portal has.
                    (song.SongBook, song.SongNumber) = (record.SongBook, record.SongNumber);
                }

                if (dto.Links is null)
                {
                    // And one that does not know the links to listen or practise keeps those.
                    song.Links = record.Links;
                }

                SongLibraryService.CopyFields(song, record);
                record.Modified = dto.Modified;
                record.ChangeVersion = ++organisation.ChangeCounter;
                written.Add(record.Id);
            }

            foreach (var deletion in deleted)
            {
                if (existing.TryGetValue(deletion.SyncId, out var record) && !record.Deleted && record.Modified <= deletion.DeletedAt)
                {
                    SongLibraryService.MarkDeleted(record, deletion.DeletedAt);
                    record.ChangeVersion = ++organisation.ChangeCounter;
                    written.Add(record.Id);
                }
            }

            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return 0;
        }, cancellationToken).ConfigureAwait(false);

        await using var read = portal.For(app.OrganisationId);
        var page = await read.Songs.AsNoTracking().Where(s => s.ChangeVersion > request.Cursor)
            .OrderBy(s => s.ChangeVersion).Take(SyncApi.PageSize + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        var more = page.Count > SyncApi.PageSize;
        page = [.. page.Take(SyncApi.PageSize)];
        var cursor = page.Count > 0 ? page[^1].ChangeVersion : request.Cursor;
        // The app's own changes need not come back to it.
        var outgoing = page.Where(s => !written.Contains(s.Id)).ToList();
        return new SongSyncResponse(
            cursor,
            [.. outgoing.Where(s => !s.Deleted).Select(s => SongDto.From(SongLibraryService.ToSong(s)))],
            [.. outgoing.Where(s => s.Deleted).Select(s => new SongDeletionDto(s.Id, s.Modified))],
            more);
    }

    /// <summary>Stores an app's song uses (each once, whoever sends it) and returns the uses of others after its cursor.</summary>
    public async Task<UsageSyncResponse> SyncUsageAsync(AppPrincipal app, UsageSyncRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(request);
        var uses = (request.Uses ?? []).Where(u => u is not null && u.SyncId != Guid.Empty).DistinctBy(u => u.SyncId).Take(SyncApi.PageSize).ToList();
        await portal.RetryOnConflictAsync(app.OrganisationId, async db =>
        {
            var organisation = await LivingOrganisationAsync(db, cancellationToken).ConfigureAwait(false);
            var ids = uses.Select(u => u.SyncId).ToList();
            var known = await db.SongUses.Where(u => ids.Contains(u.Id)).Select(u => u.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var use in uses.Where(u => !known.Contains(u.SyncId)))
            {
                db.SongUses.Add(new SongUseRecord
                {
                    Id = use.SyncId,
                    OrganisationId = organisation.Id,
                    SongId = use.SongSyncId,
                    Title = Cut(use.Title, 400),
                    Author = Cut(use.Author, 400),
                    Ccli = Cut(use.Ccli, 50),
                    Copyright = Cut(use.Copyright, 400),
                    UsedAt = use.UsedAt,
                    AppLinkId = app.LinkId,
                    ChangeVersion = ++organisation.ChangeCounter,
                });
            }

            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return 0;
        }, cancellationToken).ConfigureAwait(false);

        await using var read = portal.For(app.OrganisationId);
        var page = await read.SongUses.AsNoTracking().Where(u => u.ChangeVersion > request.Cursor)
            .OrderBy(u => u.ChangeVersion).Take(SyncApi.PageSize + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        var more = page.Count > SyncApi.PageSize;
        page = [.. page.Take(SyncApi.PageSize)];
        return new UsageSyncResponse(
            page.Count > 0 ? page[^1].ChangeVersion : request.Cursor,
            [.. page.Where(u => u.AppLinkId != app.LinkId).Select(u => new SongUseDto(u.Id, u.SongId, u.Title, u.Author, u.Ccli, u.Copyright, u.UsedAt))],
            more);
    }

    /// <summary>The organisation's library files of one kind, deleted ones included (so apps delete them too).</summary>
    public async Task<IReadOnlyList<LibraryFileDto>> ListFilesAsync(Guid organisationId, LibraryFileKind kind, CancellationToken cancellationToken = default)
    {
        await using var db = portal.For(organisationId);
        await LivingOrganisationAsync(db, cancellationToken).ConfigureAwait(false);
        var list = await db.LibraryFiles.AsNoTracking().Where(f => f.Kind == kind).OrderBy(f => f.Name).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. list.Select(f => new LibraryFileDto(f.Name, f.Size, f.Sha256, f.Modified, f.Deleted))];
    }

    /// <summary>Stores or replaces a library file. Returns its new entry.</summary>
    public async Task<LibraryFileDto> PutFileAsync(Guid organisationId, LibraryFileKind kind, string name, Stream content, DateTimeOffset? modified, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (!LibraryPath.IsValid(kind, name))
        {
            throw PortalException.Invalid("This file name cannot be used.");
        }

        Organisation organisation;
        await using (var db = portal.For(organisationId))
        {
            organisation = await LivingOrganisationAsync(db, cancellationToken).ConfigureAwait(false);
        }

        // Written first, outside the retry, so a retry does not write the file again.
        StoredFile stored;
        await using (var db = portal.For(organisationId))
        {
            stored = await files.AddAsync(db, organisation, content, name.Split('/')[^1], null, null, cancellationToken).ConfigureAwait(false);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        Guid? replaced = null;
        try
        {
            var result = await portal.RetryOnConflictAsync(organisationId, async db =>
            {
                var org = await LivingOrganisationAsync(db, cancellationToken).ConfigureAwait(false);
                var record = await db.LibraryFiles.SingleOrDefaultAsync(f => f.Kind == kind && f.Name == name, cancellationToken).ConfigureAwait(false);
                if (record is null)
                {
                    record = new LibraryFile { OrganisationId = org.Id, Kind = kind, Name = name };
                    db.LibraryFiles.Add(record);
                }

                replaced = record.StoredFileId;
                record.StoredFileId = stored.Id;
                record.Size = stored.Size;
                record.Sha256 = stored.Sha256;
                record.Modified = modified is { } m && m <= portal.Now.AddMinutes(5) ? m : portal.Now;
                record.Deleted = false;
                record.ChangeVersion = ++org.ChangeCounter;
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return new LibraryFileDto(record.Name, record.Size, record.Sha256, record.Modified, false);
            }, cancellationToken).ConfigureAwait(false);
            if (replaced is { } old)
            {
                await RemoveStoredAsync(organisationId, old, cancellationToken).ConfigureAwait(false);
            }

            return result;
        }
        catch
        {
            // Also when the upload was cancelled (the page was closed): the file must not stay behind.
            await RemoveStoredAsync(organisationId, stored.Id, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>The content of a library file; null when it does not exist or was deleted.</summary>
    public async Task<(Stream Content, LibraryFileDto File)?> OpenFileAsync(Guid organisationId, LibraryFileKind kind, string name, CancellationToken cancellationToken = default)
    {
        if (!LibraryPath.IsValid(kind, name))
        {
            return null;
        }

        await using var db = portal.For(organisationId);
        var organisation = await LivingOrganisationAsync(db, cancellationToken).ConfigureAwait(false);
        var record = await db.LibraryFiles.AsNoTracking().SingleOrDefaultAsync(f => f.Kind == kind && f.Name == name && !f.Deleted, cancellationToken).ConfigureAwait(false);
        if (record?.StoredFileId is not { } id || files.Open(organisation, id) is not { } stream)
        {
            return null;
        }

        return (stream, new LibraryFileDto(record.Name, record.Size, record.Sha256, record.Modified, false));
    }

    /// <summary>Deletes a library file, keeping a tombstone so apps delete it too. Returns false when there was none.</summary>
    public async Task<bool> DeleteFileAsync(Guid organisationId, LibraryFileKind kind, string name, CancellationToken cancellationToken = default)
    {
        if (!LibraryPath.IsValid(kind, name))
        {
            return false;
        }

        Guid? content = null;
        var deleted = await portal.RetryOnConflictAsync(organisationId, async db =>
        {
            var organisation = await LivingOrganisationAsync(db, cancellationToken).ConfigureAwait(false);
            var record = await db.LibraryFiles.SingleOrDefaultAsync(f => f.Kind == kind && f.Name == name && !f.Deleted, cancellationToken).ConfigureAwait(false);
            if (record is null)
            {
                return false;
            }

            content = record.StoredFileId;
            record.StoredFileId = null;
            record.Deleted = true;
            record.Modified = portal.Now;
            record.ChangeVersion = ++organisation.ChangeCounter;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
        if (content is { } id)
        {
            await RemoveStoredAsync(organisationId, id, cancellationToken).ConfigureAwait(false);
        }

        return deleted;
    }

    /// <summary>Schedules for the app between two dates: final ones only, unless asked for drafts too.</summary>
    public async Task<IReadOnlyList<ScheduleSummaryDto>> ListSchedulesAsync(AppPrincipal app, DateOnly from, DateOnly to, bool includeDrafts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (to < from || to.DayNumber - from.DayNumber > 3660)
        {
            throw PortalException.Invalid("Choose a period of at most ten years.");
        }

        await using var db = portal.For(app.OrganisationId);
        await LivingOrganisationAsync(db, cancellationToken).ConfigureAwait(false);
        return await schedules.ListForAppAsync(db, from, to, includeDrafts, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Writes a schedule as a .cbschedule file for the app; returns its file name.</summary>
    public async Task<string> WriteSchedulePackageAsync(AppPrincipal app, Guid scheduleId, Stream output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        await using var db = portal.For(app.OrganisationId);
        await LivingOrganisationAsync(db, cancellationToken).ConfigureAwait(false);
        return await schedules.WritePackageAsync(db, scheduleId, onlyFinal: false, output, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Stores a schedule file sent by the app (only when its user asks) as a new draft.</summary>
    public async Task<Guid> UploadScheduleAsync(AppPrincipal app, Stream package, DateOnly date, string title, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        await using var db = portal.For(app.OrganisationId);
        await LivingOrganisationAsync(db, cancellationToken).ConfigureAwait(false);
        var scratch = Path.Combine(Path.GetTempPath(), "cantibeam-portal");
        return await schedules.ImportPackageAsync(db, app.UserId, package, date, title, scratch, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Replaces a schedule's items with those of a file sent by the app (only when its user asks).</summary>
    public async Task<ScheduleSummaryDto> ReplaceScheduleAsync(AppPrincipal app, Guid scheduleId, int version, Stream package, bool reopen = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        await using var db = portal.For(app.OrganisationId);
        await LivingOrganisationAsync(db, cancellationToken).ConfigureAwait(false);
        var scratch = Path.Combine(Path.GetTempPath(), "cantibeam-portal");
        return await schedules.ReplacePackageAsync(db, app.UserId, scheduleId, version, reopen, package, scratch, cancellationToken).ConfigureAwait(false);
    }

    private async Task RemoveStoredAsync(Guid organisationId, Guid storedId, CancellationToken cancellationToken)
    {
        await using var db = portal.For(organisationId);
        await db.StoredFiles.Where(f => f.Id == storedId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        files.Delete(organisationId, storedId);
    }

    // The organisation of the context, tracked (its change counter is raised); refused while it is blocked or being deleted.
    private static async Task<Organisation> LivingOrganisationAsync(PortalDbContext db, CancellationToken cancellationToken)
    {
        var organisation = await db.Organisations.SingleOrDefaultAsync(o => o.Id == db.CurrentOrganisationId, cancellationToken).ConfigureAwait(false);
        return organisation is { IsOpen: true } ? organisation : throw PortalException.Forbidden();
    }

    private static string Cut(string? text, int max) => text is null ? string.Empty : text.Length <= max ? text : text[..max];
}
