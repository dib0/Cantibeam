using Cantibeam.Portal.Services.Security;
using Cantibeam.Core.Schedules;
using Cantibeam.Portal.Data;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Storage;
using Cantibeam.Sync.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Schedule = Cantibeam.Core.Schedules.Schedule;

namespace Cantibeam.Portal.Services.Planning;

/// <summary>A schedule in a list.</summary>
/// <summary>A schedule template in a list.</summary>
public sealed record TemplateListItem(Guid Id, string Name, int ItemCount, DateTimeOffset Modified);

public sealed record ScheduleListItem(Guid Id, DateOnly Date, string Title, ScheduleStatus Status, int ItemCount, DateTimeOffset Modified, string? LockedBy);

/// <summary>A deleted schedule in the trash, with when it goes for good.</summary>
public sealed record DeletedSchedule(Guid Id, DateOnly Date, string Title, int ItemCount, DateTimeOffset DeletedAt, string DeletedBy, DateTimeOffset PurgedAt);

/// <summary>A media file of a schedule.</summary>
/// <param name="Sha256">The hash of its content, to tell whether it is the same file as one in the library.</param>
public sealed record ScheduleFileView(Guid Id, string FileName, long Size, string Path, string Sha256 = "");

/// <summary>A schedule opened for viewing or editing.</summary>
/// <param name="Version">Pass back to <see cref="ScheduleService.SaveAsync"/>; a save based on an older version is refused.</param>
/// <param name="LockedBy">The name of the person editing it, when that is someone else.</param>
/// <param name="LockedByMe">True when the current user holds the edit lock.</param>
public sealed record ScheduleDetail(
    Guid Id, DateOnly Date, string Title, ScheduleStatus Status, IReadOnlyList<ScheduleItem> Items, IReadOnlyList<ScheduleFileView> Files,
    int Version, string? LockedBy, bool LockedByMe, DateTimeOffset Modified, string ModifiedBy);

/// <summary>The outcome of asking for the edit lock.</summary>
/// <param name="Acquired">True when the user now holds the lock.</param>
/// <param name="HolderName">Who holds it otherwise.</param>
/// <param name="Until">When the lock ends unless renewed.</param>
/// <param name="Version">The schedule's version after taking the lock: what the next save must pass.</param>
public sealed record LockResult(bool Acquired, string? HolderName, DateTimeOffset? Until, int Version);

/// <summary>
/// Planning schedules together: one person edits at a time (an edit lock that the editor renews while the page
/// is open), everyone else reads. Media are stored encrypted with the schedule and deleted with it.
/// </summary>
public sealed class ScheduleService(PortalDb portal, OrganisationFiles files, AuditLog audit, ILogger<ScheduleService> logger)
{
    /// <summary>The most items a schedule can hold.</summary>
    public const int MaxItems = 300;

    /// <summary>The organisation's schedules from <paramref name="from"/> on (all when null), by date.</summary>
    public async Task<IReadOnlyList<ScheduleListItem>> ListAsync(Guid userId, DateOnly? from, DateOnly? to, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var query = db.Schedules.AsNoTracking();
        if (from is { } start)
        {
            query = query.Where(s => s.Date >= start);
        }

        if (to is { } end)
        {
            query = query.Where(s => s.Date <= end);
        }

        var schedules = await query.OrderBy(s => s.Date).ThenBy(s => s.Title).Take(1000).ToListAsync(cancellationToken).ConfigureAwait(false);
        var names = await NamesAsync(db, schedules.Where(s => s.IsLocked(portal.Now) && s.LockedById != userId).Select(s => s.LockedById!.Value), cancellationToken).ConfigureAwait(false);
        return [.. schedules.Select(s => new ScheduleListItem(s.Id, s.Date, s.Title, s.Status, s.ItemCount, s.Modified,
            s.IsLocked(portal.Now) && s.LockedById != userId ? names.GetValueOrDefault(s.LockedById!.Value) : null))];
    }

    /// <summary>Creates an empty schedule (as a draft unless said otherwise) and returns its id.</summary>
    public async Task<Guid> CreateAsync(Guid userId, DateOnly date, string title, ScheduleStatus status = ScheduleStatus.Draft, CancellationToken cancellationToken = default)
    {
        var name = Organisations.OrganisationService.RequireText(title, 200, "Enter a title for the schedule.");
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var schedule = new PortalSchedule
        {
            OrganisationId = db.CurrentOrganisationId,
            Date = date,
            Title = name,
            Status = Enum.IsDefined(status) ? status : ScheduleStatus.Draft,
            CreatedById = userId,
            CreatedAt = portal.Now,
            ModifiedById = userId,
            Modified = portal.Now,
        };
        db.Schedules.Add(schedule);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return schedule.Id;
    }

    /// <summary>
    /// Creates a draft schedule with the items of another schedule, its media files copied with it, and returns its
    /// id. The usual way to plan a service like an earlier one.
    /// </summary>
    public async Task<Guid> CopyAsync(Guid userId, Guid sourceId, DateOnly date, string title, CancellationToken cancellationToken = default)
    {
        var id = await CreateAsync(userId, date, title, cancellationToken: cancellationToken).ConfigureAwait(false);
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var source = await FindAsync(db, sourceId, cancellationToken).ConfigureAwait(false);
        var schedule = await FindAsync(db, id, cancellationToken).ConfigureAwait(false);
        var organisation = await db.Organisations.SingleAsync(o => o.Id == db.CurrentOrganisationId, cancellationToken).ConfigureAwait(false);
        var items = ScheduleFile.ItemsFromJson(source.ItemsJson, p => p);
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        var copies = new List<StoredFile>();
        try
        {
            foreach (var file in await db.StoredFiles.AsNoTracking().Where(f => f.ScheduleId == sourceId).ToListAsync(cancellationToken).ConfigureAwait(false))
            {
                await using var content = files.Open(organisation, file.Id);
                if (content is null)
                {
                    continue; // Gone from the store: the item keeps a path the editor shows as missing.
                }

                var copy = await files.AddAsync(db, organisation, content, file.FileName, file.ContentType, id, cancellationToken).ConfigureAwait(false);
                copies.Add(copy);
                paths[OrganisationFiles.SchedulePath(file)] = OrganisationFiles.SchedulePath(copy);
            }

            schedule.ItemsJson = ScheduleFile.ItemsToJson(items, p => paths.GetValueOrDefault(p, p));
            schedule.ItemCount = items.Count;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            foreach (var copy in copies)
            {
                files.Delete(copy.OrganisationId, copy.Id);
            }

            throw;
        }

        return id;
    }

    /// <summary>The organisation's schedule templates, by name.</summary>
    public async Task<IReadOnlyList<TemplateListItem>> ListTemplatesAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var templates = await db.ScheduleTemplates.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. templates.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).Select(t => new TemplateListItem(t.Id, t.Name, t.ItemCount, t.Modified))];
    }

    /// <summary>
    /// Saves the items of a schedule as a template named <paramref name="name"/>, replacing a template of that name.
    /// Media are left out (pictures, videos, music, presentations, and text backgrounds): they belong to one service.
    /// </summary>
    public async Task<Guid> SaveTemplateAsync(Guid userId, Guid scheduleId, string name, CancellationToken cancellationToken = default)
    {
        var templateName = Organisations.OrganisationService.RequireText(name, 200, "Enter a name for the template.");
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var schedule = await FindAsync(db, scheduleId, cancellationToken).ConfigureAwait(false);
        var items = WithoutMedia(ScheduleFile.ItemsFromJson(schedule.ItemsJson, p => p));
        var existing = await db.ScheduleTemplates.ToListAsync(cancellationToken).ConfigureAwait(false);
        var template = existing.FirstOrDefault(t => string.Equals(t.Name, templateName, StringComparison.OrdinalIgnoreCase));
        if (template is null)
        {
            if (existing.Count >= MaxTemplates)
            {
                throw PortalException.Invalid("An organisation can keep at most {0} templates.", MaxTemplates);
            }

            template = new ScheduleTemplate { OrganisationId = db.CurrentOrganisationId };
            db.ScheduleTemplates.Add(template);
        }

        template.Name = templateName;
        template.ItemsJson = ScheduleFile.ItemsToJson(items, p => p);
        template.ItemCount = items.Count;
        template.Modified = portal.Now;
        template.ModifiedById = userId;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return template.Id;
    }

    /// <summary>Creates a draft schedule with these items (such as the standard liturgy) and returns its id.</summary>
    public async Task<Guid> CreateWithItemsAsync(Guid userId, DateOnly date, string title, IReadOnlyList<ScheduleItem> items, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        var id = await CreateAsync(userId, date, title, cancellationToken: cancellationToken).ConfigureAwait(false);
        await using var save = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var schedule = await FindAsync(save, id, cancellationToken).ConfigureAwait(false);
        schedule.ItemsJson = ScheduleFile.ItemsToJson(items, p => p);
        schedule.ItemCount = items.Count;
        await save.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return id;
    }

    /// <summary>The most templates an organisation keeps.</summary>
    public const int MaxTemplates = 50;

    /// <summary>Creates a draft schedule with the items of a template and returns its id.</summary>
    public async Task<Guid> CreateFromTemplateAsync(Guid userId, Guid templateId, DateOnly date, string title, CancellationToken cancellationToken = default)
    {
        string json;
        int count;
        await using (var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false))
        {
            var template = await db.ScheduleTemplates.AsNoTracking().SingleOrDefaultAsync(t => t.Id == templateId, cancellationToken).ConfigureAwait(false)
                           ?? throw PortalException.NotFound();
            (json, count) = (template.ItemsJson, template.ItemCount);
        }

        var id = await CreateAsync(userId, date, title, cancellationToken: cancellationToken).ConfigureAwait(false);
        await using var save = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var schedule = await FindAsync(save, id, cancellationToken).ConfigureAwait(false);
        schedule.ItemsJson = json;
        schedule.ItemCount = count;
        await save.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return id;
    }

    /// <summary>Deletes a template; schedules made from it keep their items.</summary>
    public async Task DeleteTemplateAsync(Guid userId, Guid templateId, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var template = await db.ScheduleTemplates.SingleOrDefaultAsync(t => t.Id == templateId, cancellationToken).ConfigureAwait(false)
                       ?? throw PortalException.NotFound();
        db.ScheduleTemplates.Remove(template);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    // Items that need no file of one service: media items are left out, and a text keeps its words but not its background.
    internal static List<ScheduleItem> WithoutMedia(IEnumerable<ScheduleItem> items)
    {
        var kept = new List<ScheduleItem>();
        foreach (var item in items)
        {
            if (item is TextItem text)
            {
                text.BackgroundPath = text.BackgroundName = null;
                kept.Add(text);
            }
            else if (item.Files.Count == 0)
            {
                kept.Add(item);
            }
        }

        return kept;
    }

    /// <summary>A schedule with its items and files.</summary>
    public async Task<ScheduleDetail> GetAsync(Guid userId, Guid scheduleId, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var schedule = await FindAsync(db, scheduleId, cancellationToken).ConfigureAwait(false);
        return await DetailAsync(db, schedule, userId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Asks for the edit lock. Granted when nobody else holds it (or their lock ran out); the holder gets it
    /// renewed. Otherwise says who is editing.
    /// </summary>
    public async Task<LockResult> AcquireLockAsync(Guid userId, Guid scheduleId, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var schedule = await FindAsync(db, scheduleId, cancellationToken).ConfigureAwait(false);
        var now = portal.Now;
        if (schedule.IsLocked(now) && schedule.LockedById != userId)
        {
            var names = await NamesAsync(db, [schedule.LockedById!.Value], cancellationToken).ConfigureAwait(false);
            return new LockResult(false, names.GetValueOrDefault(schedule.LockedById!.Value), schedule.LockedUntil, schedule.Version);
        }

        schedule.LockedById = userId;
        schedule.LockedUntil = now + PortalSchedule.LockLifetime;
        try
        {
            // The version check makes two people asking at the same moment end with one lock holder.
            schedule.Version++;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return await AcquireLockAsync(userId, scheduleId, cancellationToken).ConfigureAwait(false);
        }

        return new LockResult(true, null, schedule.LockedUntil, schedule.Version);
    }

    /// <summary>Gives up the edit lock, if the user holds it.</summary>
    public async Task ReleaseLockAsync(Guid userId, Guid scheduleId, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        await db.Schedules.Where(s => s.Id == scheduleId && s.LockedById == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.LockedById, (Guid?)null).SetProperty(x => x.LockedUntil, (DateTimeOffset?)null), cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Saves the date, title, status and items. The user must hold the edit lock and have read the latest
    /// version. Media files no longer used by any item are deleted. Returns the new version.
    /// </summary>
    public Task<int> SaveAsync(Guid userId, Guid scheduleId, int version, DateOnly date, string title, ScheduleStatus status, IReadOnlyList<ScheduleItem> items, CancellationToken cancellationToken = default) =>
        SaveAsync(userId, scheduleId, version, date, title, status, items, keepUnusedFiles: false, cancellationToken);

    /// <summary>
    /// Saves like <see cref="SaveAsync(Guid, Guid, int, DateOnly, string, ScheduleStatus, IReadOnlyList{ScheduleItem}, CancellationToken)"/>,
    /// but keeps media files that no item uses any more: an editor that saves while the user works keeps them until
    /// the user is done, so an item removed by mistake can come back with its file. The next ordinary save deletes them.
    /// </summary>
    public Task<int> SaveKeepingFilesAsync(Guid userId, Guid scheduleId, int version, DateOnly date, string title, ScheduleStatus status, IReadOnlyList<ScheduleItem> items, CancellationToken cancellationToken = default) =>
        SaveAsync(userId, scheduleId, version, date, title, status, items, keepUnusedFiles: true, cancellationToken);

    private async Task<int> SaveAsync(Guid userId, Guid scheduleId, int version, DateOnly date, string title, ScheduleStatus status, IReadOnlyList<ScheduleItem> items, bool keepUnusedFiles, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        var name = Organisations.OrganisationService.RequireText(title, 200, "Enter a title for the schedule.");
        if (items.Count > MaxItems)
        {
            throw PortalException.Invalid("A schedule can hold at most {0} items.", MaxItems);
        }

        if (!Enum.IsDefined(status))
        {
            throw PortalException.Invalid("Choose draft or ready.");
        }

        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var schedule = await FindAsync(db, scheduleId, cancellationToken).ConfigureAwait(false);
        RequireLock(schedule, userId);
        if (schedule.Version != version)
        {
            throw PortalException.Conflict("Someone else changed this schedule in the meantime. Open it again to see their changes.");
        }

        var own = await db.StoredFiles.Where(f => f.ScheduleId == scheduleId).ToListAsync(cancellationToken).ConfigureAwait(false);
        var ownIds = own.Select(f => f.Id).ToHashSet();
        var used = new HashSet<Guid>();
        foreach (var path in items.SelectMany(i => i.Files))
        {
            // Only this schedule's own files: a path cannot point at another schedule's (or organisation's) file.
            if (OrganisationFiles.FileIdOf(path) is not { } id || !ownIds.Contains(id))
            {
                throw PortalException.Invalid("An item refers to a file that is not part of this schedule.");
            }

            used.Add(id);
        }

        schedule.Date = date;
        schedule.Title = name;
        schedule.Status = status;
        schedule.ItemsJson = ScheduleFile.ItemsToJson(items, p => p);
        schedule.ItemCount = items.Count;
        schedule.Modified = portal.Now;
        schedule.ModifiedById = userId;
        schedule.LockedUntil = portal.Now + PortalSchedule.LockLifetime;
        schedule.Version++;
        schedule.Revision++;
        var unused = keepUnusedFiles ? [] : own.Where(f => !used.Contains(f.Id)).ToList();
        db.StoredFiles.RemoveRange(unused);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new PortalException(PortalErrorKind.Conflict, "Someone else changed this schedule in the meantime. Open it again to see their changes.", ex);
        }

        foreach (var file in unused)
        {
            files.Delete(file.OrganisationId, file.Id);
        }

        return schedule.Version;
    }

    /// <summary>Marks a schedule draft or final. Refused while someone else is editing it.</summary>
    public async Task SetStatusAsync(Guid userId, Guid scheduleId, ScheduleStatus status, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(status))
        {
            throw PortalException.Invalid("Choose draft or ready.");
        }

        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var schedule = await FindAsync(db, scheduleId, cancellationToken).ConfigureAwait(false);
        RequireNotLockedByOther(schedule, userId);
        schedule.Status = status;
        schedule.Modified = portal.Now;
        schedule.ModifiedById = userId;
        schedule.Version++;
        schedule.Revision++;
        await SaveOrConflictAsync(db, cancellationToken).ConfigureAwait(false);
    }

    // Someone saved, locked or deleted the schedule between the read and this save: said as a refusal, not as an error.
    private static async Task SaveOrConflictAsync(PortalDbContext db, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new PortalException(PortalErrorKind.Conflict, "Someone else changed this schedule in the meantime. Open it again to see their changes.", ex);
        }
    }

    /// <summary>How long a deleted schedule waits in the trash before it is removed with its files and notes.</summary>
    public static readonly TimeSpan TrashLifetime = TimeSpan.FromDays(14);

    /// <summary>
    /// Moves a schedule to the trash, where anyone in the organisation can restore it for
    /// <see cref="TrashLifetime"/>. Refused while someone else is editing it.
    /// </summary>
    public async Task DeleteAsync(Guid userId, Guid scheduleId, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var schedule = await FindAsync(db, scheduleId, cancellationToken).ConfigureAwait(false);
        RequireNotLockedByOther(schedule, userId);
        schedule.DeletedAt = portal.Now;
        schedule.DeletedById = userId;
        schedule.LockedById = null;
        schedule.LockedUntil = null;
        schedule.Version++;
        var user = await db.Users.SingleAsync(u => u.Id == userId, cancellationToken).ConfigureAwait(false);
        audit.Add(db, user.OrganisationId, user, AuditAction.ScheduleDeleted, $"{schedule.Date:yyyy-MM-dd} {schedule.Title}");
        await SaveOrConflictAsync(db, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The organisation's deleted schedules that can still be restored, most recently deleted first.</summary>
    public async Task<IReadOnlyList<DeletedSchedule>> ListDeletedAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var deleted = await Trash(db).AsNoTracking().OrderByDescending(s => s.DeletedAt).ToListAsync(cancellationToken).ConfigureAwait(false);
        var names = await NamesAsync(db, deleted.Select(s => s.DeletedById ?? Guid.Empty), cancellationToken).ConfigureAwait(false);
        return [.. deleted.Select(s => new DeletedSchedule(s.Id, s.Date, s.Title, s.ItemCount, s.DeletedAt!.Value,
            names.GetValueOrDefault(s.DeletedById ?? Guid.Empty, "?"), s.DeletedAt.Value + TrashLifetime))];
    }

    /// <summary>Takes a schedule out of the trash, as it was when it was deleted.</summary>
    public async Task RestoreAsync(Guid userId, Guid scheduleId, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var schedule = await Trash(db).SingleOrDefaultAsync(s => s.Id == scheduleId, cancellationToken).ConfigureAwait(false) ?? throw PortalException.NotFound();
        schedule.DeletedAt = null;
        schedule.DeletedById = null;
        schedule.Version++;
        var user = await db.Users.SingleAsync(u => u.Id == userId, cancellationToken).ConfigureAwait(false);
        audit.Add(db, user.OrganisationId, user, AuditAction.ScheduleRestored, $"{schedule.Date:yyyy-MM-dd} {schedule.Title}");
        await SaveOrConflictAsync(db, cancellationToken).ConfigureAwait(false);
    }

    // The organisation's schedules in the trash: past the filter that hides them, but kept to this organisation.
    private static IQueryable<PortalSchedule> Trash(PortalDbContext db) =>
        db.Schedules.IgnoreQueryFilters().Where(s => s.OrganisationId == db.CurrentOrganisationId && s.DeletedAt != null);

    /// <summary>
    /// Stores a media file for the schedule and returns the item that shows it (picture, video, audio or
    /// presentation), for the editor to add. The user must hold the edit lock.
    /// </summary>
    public async Task<ScheduleItem> AddFileAsync(Guid userId, Guid scheduleId, Stream content, string fileName, string? contentType, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (ScheduleItemTypes.ForFile(fileName ?? string.Empty) is null)
        {
            throw PortalException.Invalid("Cantibeam cannot show this kind of file. Add pictures, videos, music, PDF or PowerPoint files.");
        }

        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var schedule = await FindAsync(db, scheduleId, cancellationToken).ConfigureAwait(false);
        RequireLock(schedule, userId);
        var organisation = await db.Organisations.SingleAsync(o => o.Id == db.CurrentOrganisationId, cancellationToken).ConfigureAwait(false);
        var stored = await files.AddAsync(db, organisation, content, fileName!, contentType, scheduleId, cancellationToken).ConfigureAwait(false);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            files.Delete(organisation.Id, stored.Id);
            throw;
        }

        return ItemFor(OrganisationFiles.SchedulePath(stored), stored.FileName);
    }

    /// <summary>
    /// Takes a copy of a standard presentation of the library (<paramref name="name"/>, such as
    /// "presentations/welcome.pptx") for the schedule and returns the item that shows it, for the editor to add. A
    /// copy, so the service keeps the slides it was planned with when the standard presentation is replaced later.
    /// The user must hold the edit lock.
    /// </summary>
    public async Task<ScheduleItem> AddStandardPresentationAsync(Guid userId, Guid scheduleId, string name, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var schedule = await FindAsync(db, scheduleId, cancellationToken).ConfigureAwait(false);
        RequireLock(schedule, userId);
        var organisation = await db.Organisations.SingleAsync(o => o.Id == db.CurrentOrganisationId, cancellationToken).ConfigureAwait(false);
        var standard = LibraryPath.IsPresentation(name)
            ? await db.LibraryFiles.AsNoTracking().SingleOrDefaultAsync(f => f.Kind == LibraryFileKind.Media && f.Name == name && !f.Deleted, cancellationToken).ConfigureAwait(false)
            : null;
        if (standard?.StoredFileId is not { } contentId || files.Open(organisation, contentId) is not { } content)
        {
            throw PortalException.Invalid("This standard presentation is no longer in the library.");
        }

        StoredFile stored;
        await using (content.ConfigureAwait(false))
        {
            stored = await files.AddAsync(db, organisation, content, name.Split('/')[^1], null, scheduleId, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            files.Delete(organisation.Id, stored.Id);
            throw;
        }

        return ItemFor(OrganisationFiles.SchedulePath(stored), stored.FileName);
    }

    /// <summary>Opens a media file of a schedule (for previews and downloads); null when it is not the schedule's.</summary>
    public async Task<(Stream Content, string FileName, string ContentType)?> OpenFileAsync(Guid userId, Guid scheduleId, Guid fileId, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var file = await db.StoredFiles.AsNoTracking().SingleOrDefaultAsync(f => f.Id == fileId && f.ScheduleId == scheduleId, cancellationToken).ConfigureAwait(false);
        if (file is null)
        {
            return null;
        }

        var organisation = await db.Organisations.AsNoTracking().SingleAsync(o => o.Id == db.CurrentOrganisationId, cancellationToken).ConfigureAwait(false);
        var stream = files.Open(organisation, file.Id);
        return stream is null ? null : (stream, file.FileName, file.ContentType);
    }

    /// <summary>Writes the schedule as a Cantibeam schedule file (.cbschedule) with its media, for a member.</summary>
    public async Task<string> WritePackageAsync(Guid userId, Guid scheduleId, Stream output, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        return await WritePackageAsync(db, scheduleId, onlyFinal: false, output, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The schedules a linked app may see: final ones only, unless <paramref name="includeDrafts"/>.</summary>
    internal async Task<IReadOnlyList<ScheduleSummaryDto>> ListForAppAsync(PortalDbContext db, DateOnly from, DateOnly to, bool includeDrafts, CancellationToken cancellationToken)
    {
        var query = db.Schedules.AsNoTracking().Where(s => s.Date >= from && s.Date <= to);
        if (!includeDrafts)
        {
            query = query.Where(s => s.Status == ScheduleStatus.Final);
        }

        var list = await query.OrderBy(s => s.Date).ThenBy(s => s.Title).Take(500).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. list.Select(s => new ScheduleSummaryDto(s.Id, s.Date, s.Title, s.Status, s.Modified, s.ItemCount, s.Revision))];
    }

    /// <summary>Writes a schedule file; returns a file name for it. With <paramref name="onlyFinal"/>, drafts are not found.</summary>
    internal async Task<string> WritePackageAsync(PortalDbContext db, Guid scheduleId, bool onlyFinal, Stream output, CancellationToken cancellationToken)
    {
        var schedule = await FindAsync(db, scheduleId, cancellationToken).ConfigureAwait(false);
        if (onlyFinal && schedule.Status != ScheduleStatus.Final)
        {
            throw PortalException.NotFound();
        }

        var organisation = await db.Organisations.AsNoTracking().SingleAsync(o => o.Id == db.CurrentOrganisationId, cancellationToken).ConfigureAwait(false);
        var own = await db.StoredFiles.AsNoTracking().Where(f => f.ScheduleId == scheduleId).Select(f => f.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var package = new Schedule();
        foreach (var item in ScheduleFile.ItemsFromJson(schedule.ItemsJson, p => p))
        {
            package.Items.Add(item);
        }

        await ScheduleFile.WritePackageAsync(package, output, (path, _) =>
            Task.FromResult(OrganisationFiles.FileIdOf(path) is { } id && own.Contains(id) ? files.Open(organisation, id) : null), cancellationToken).ConfigureAwait(false);
        return PackageFileName(schedule);
    }

    /// <summary>Uploads a schedule file from an app as a new draft. Returns its id.</summary>
    internal async Task<Guid> ImportPackageAsync(PortalDbContext db, Guid userId, Stream package, DateOnly date, string title, string scratchDirectory, CancellationToken cancellationToken)
    {
        var organisation = await db.Organisations.SingleAsync(o => o.Id == db.CurrentOrganisationId, cancellationToken).ConfigureAwait(false);
        var schedule = new PortalSchedule
        {
            OrganisationId = organisation.Id,
            Date = date,
            Title = Organisations.OrganisationService.RequireText(title, 200, "Enter a title for the schedule."),
            CreatedById = userId,
            CreatedAt = portal.Now,
            ModifiedById = userId,
            Modified = portal.Now,
        };
        var stored = new List<StoredFile>();
        try
        {
            var items = await ReadPackageAsync(db, organisation, schedule.Id, package, scratchDirectory, stored, cancellationToken).ConfigureAwait(false);
            schedule.ItemsJson = ScheduleFile.ItemsToJson(items, p => p);
            schedule.ItemCount = items.Count;
            db.Schedules.Add(schedule);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return schedule.Id;
        }
        catch
        {
            DeleteStored(organisation.Id, stored);
            throw;
        }
    }

    /// <summary>
    /// Replaces the items of a schedule with those of a file from an app (its user saving changes made in the app).
    /// Refused when someone is editing it on the portal, or when it changed after the app read
    /// <paramref name="version"/> (its <see cref="PortalSchedule.Revision"/>). A schedule that is ready is refused
    /// with <see cref="ReadyOnPortal"/> unless <paramref name="reopen"/> says its user agreed that it becomes a
    /// draft again. The date and title stay. Media files no item uses any more are deleted. Returns the schedule as
    /// it is now.
    /// </summary>
    internal async Task<ScheduleSummaryDto> ReplacePackageAsync(PortalDbContext db, Guid userId, Guid scheduleId, int version, bool reopen, Stream package, string scratchDirectory, CancellationToken cancellationToken)
    {
        var organisation = await db.Organisations.SingleAsync(o => o.Id == db.CurrentOrganisationId, cancellationToken).ConfigureAwait(false);
        var schedule = await FindAsync(db, scheduleId, cancellationToken).ConfigureAwait(false);
        RequireNotLockedByOther(schedule, userId);
        if (schedule.Revision != version)
        {
            throw PortalException.Conflict("Someone changed this schedule on the portal after you opened it.");
        }

        if (schedule.Status == ScheduleStatus.Final && !reopen)
        {
            throw PortalException.Invalid(ReadyOnPortal);
        }

        var stored = new List<StoredFile>();
        try
        {
            var items = await ReadPackageAsync(db, organisation, schedule.Id, package, scratchDirectory, stored, cancellationToken).ConfigureAwait(false);
            var keep = stored.Select(f => f.Id).ToHashSet();
            var old = await db.StoredFiles.Where(f => f.ScheduleId == scheduleId && !keep.Contains(f.Id)).ToListAsync(cancellationToken).ConfigureAwait(false);
            schedule.ItemsJson = ScheduleFile.ItemsToJson(items, p => p);
            schedule.ItemCount = items.Count;
            schedule.Status = ScheduleStatus.Draft;
            schedule.Modified = portal.Now;
            schedule.ModifiedById = userId;
            schedule.Version++;
            schedule.Revision++;
            db.StoredFiles.RemoveRange(old);
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateConcurrencyException ex)
            {
                throw new PortalException(PortalErrorKind.Conflict, "Someone changed this schedule on the portal after you opened it.", ex);
            }

            DeleteStored(organisation.Id, old);
            return new ScheduleSummaryDto(schedule.Id, schedule.Date, schedule.Title, schedule.Status, schedule.Modified, schedule.ItemCount, schedule.Revision);
        }
        catch
        {
            DeleteStored(organisation.Id, stored);
            throw;
        }
    }

    /// <summary>
    /// What an app is told when it saves over a schedule that is ready: the sync API answers this with status 423, so
    /// the app can ask its user and send again with the agreement. Apps show their own words for it; an app from
    /// before this rule shows this English text.
    /// </summary>
    public const string ReadyOnPortal = "This schedule is ready on the portal. Put it back to draft there first.";

    private void DeleteStored(Guid organisationId, IEnumerable<StoredFile> stored)
    {
        foreach (var file in stored)
        {
            files.Delete(organisationId, file.Id);
        }
    }

    // Reads a schedule file from an app: its media are stored as files of schedule scheduleId (listed in stored, so a
    // failure can remove them), and the items come back pointing at them. Items whose media did not come along are left out.
    private async Task<List<ScheduleItem>> ReadPackageAsync(PortalDbContext db, Organisation organisation, Guid scheduleId, Stream package, string scratchDirectory, List<StoredFile> stored, CancellationToken cancellationToken)
    {
        var work = Path.Combine(scratchDirectory, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var file = Path.Combine(work, "upload" + ScheduleFile.Extension);
            await using (var target = File.Create(file))
            {
                await CopyLimitedAsync(package, target, files.MaxBytes, cancellationToken).ConfigureAwait(false);
            }

            Schedule loaded;
            try
            {
                loaded = await ScheduleFile.LoadAsync(file, Path.Combine(work, "media"), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException)
            {
                throw new PortalException(PortalErrorKind.Invalid, "This is not a Cantibeam schedule file.", ex);
            }

            var paths = new Dictionary<string, string>(StringComparer.Ordinal);
            var mediaRoot = Path.GetFullPath(Path.Combine(work, "media")) + Path.DirectorySeparatorChar;
            foreach (var path in loaded.Items.SelectMany(i => i.Files).Distinct(StringComparer.Ordinal))
            {
                // Only media that came inside the package; a path to the uploader's own disk is left as it is.
                if (!Path.GetFullPath(path).StartsWith(mediaRoot, StringComparison.Ordinal) || !File.Exists(path))
                {
                    continue;
                }

                var name = loaded.Items.Select(i => DisplayName(i, path)).FirstOrDefault(n => n is not null) ?? Path.GetFileName(path);
                await using var input = File.OpenRead(path);
                var record = await files.AddAsync(db, organisation, input, name, null, scheduleId, cancellationToken).ConfigureAwait(false);
                stored.Add(record);
                paths[path] = OrganisationFiles.SchedulePath(record);
            }

            var imported = ScheduleFile.ItemsFromJson(ScheduleFile.ItemsToJson(loaded.Items, p => paths.GetValueOrDefault(p, p)), p => p);

            // An announcement whose background did not come along keeps its text, on the theme's background.
            foreach (var text in imported.OfType<TextItem>().Where(t => t.BackgroundPath is { } b && OrganisationFiles.FileIdOf(b) is null))
            {
                (text.BackgroundPath, text.BackgroundName) = (null, null);
            }

            return imported.Where(i => i.Files.All(p => OrganisationFiles.FileIdOf(p) is not null)).Take(MaxItems).ToList();
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }

    /// <summary>
    /// Deletes schedules whose date is more than the organisation's retention days ago, and schedules that were in
    /// the trash longer than <see cref="TrashLifetime"/>, with their files and notes, across all organisations.
    /// Returns how many.
    /// </summary>
    public async Task<int> PurgeExpiredAsync(CancellationToken cancellationToken = default)
    {
        List<(Guid Id, int Days)> organisations;
        await using (var db = portal.Unscoped())
        {
            organisations = [.. (await db.Organisations.AsNoTracking().Select(o => new { o.Id, o.RetentionDays }).ToListAsync(cancellationToken).ConfigureAwait(false))
                .Select(o => (o.Id, o.RetentionDays))];
        }

        var today = DateOnly.FromDateTime(portal.Now.UtcDateTime);
        var count = 0;
        foreach (var (id, days) in organisations)
        {
            await using var db = portal.For(id);
            var last = today.AddDays(-Math.Max(1, days));
            var trashedBefore = portal.Now - TrashLifetime;
            var expired = await db.Schedules.IgnoreQueryFilters()
                .Where(s => s.OrganisationId == id && (s.Date < last || s.DeletedAt < trashedBefore))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var schedule in expired)
            {
                await DeleteScheduleAsync(db, schedule, cancellationToken).ConfigureAwait(false);
                count++;
            }
        }

        return count;
    }

    private async Task DeleteScheduleAsync(PortalDbContext db, PortalSchedule schedule, CancellationToken cancellationToken)
    {
        var own = await db.StoredFiles.Where(f => f.ScheduleId == schedule.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        await db.Notes.Where(n => n.ScheduleId == schedule.Id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.ScheduleComments.Where(c => c.ScheduleId == schedule.Id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.ScheduleRoles.Where(r => r.ScheduleId == schedule.Id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.SongProposals.Where(p => p.ScheduleId == schedule.Id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        // The temporary chat groups made for this service go with it.
        await Chat.ChatService.DeleteForScheduleAsync(db, files, schedule.Id, cancellationToken).ConfigureAwait(false);
        db.StoredFiles.RemoveRange(own);
        db.Schedules.Remove(schedule);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        foreach (var file in own)
        {
            files.Delete(file.OrganisationId, file.Id);
        }

        logger.LogInformation("Schedule {Schedule} deleted with {Files} files", schedule.Id, own.Count);
    }

    private async Task<ScheduleDetail> DetailAsync(PortalDbContext db, PortalSchedule schedule, Guid userId, CancellationToken cancellationToken)
    {
        var now = portal.Now;
        var lockedByOther = schedule.IsLocked(now) && schedule.LockedById != userId;
        var names = await NamesAsync(db, lockedByOther ? [schedule.LockedById!.Value, schedule.ModifiedById] : [schedule.ModifiedById], cancellationToken).ConfigureAwait(false);
        var own = await db.StoredFiles.AsNoTracking().Where(f => f.ScheduleId == schedule.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new ScheduleDetail(
            schedule.Id, schedule.Date, schedule.Title, schedule.Status, ScheduleFile.ItemsFromJson(schedule.ItemsJson, p => p),
            [.. own.OrderBy(f => f.FileName, StringComparer.CurrentCultureIgnoreCase).Select(f => new ScheduleFileView(f.Id, f.FileName, f.Size, OrganisationFiles.SchedulePath(f), f.Sha256))],
            schedule.Version, lockedByOther ? names.GetValueOrDefault(schedule.LockedById!.Value) : null,
            schedule.IsLocked(now) && schedule.LockedById == userId, schedule.Modified, names.GetValueOrDefault(schedule.ModifiedById) ?? string.Empty);
    }

    private void RequireLock(PortalSchedule schedule, Guid userId)
    {
        if (!(schedule.LockedById == userId && schedule.LockedUntil > portal.Now))
        {
            throw PortalException.Conflict("Start editing first; someone else may be editing this schedule.");
        }
    }

    private void RequireNotLockedByOther(PortalSchedule schedule, Guid userId)
    {
        if (schedule.IsLocked(portal.Now) && schedule.LockedById != userId)
        {
            throw PortalException.Conflict("Someone else is editing this schedule.");
        }
    }

    private async Task<PortalDbContext> MemberDbAsync(Guid userId, CancellationToken cancellationToken) =>
        (await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false)).Db;

    private static async Task<PortalSchedule> FindAsync(PortalDbContext db, Guid scheduleId, CancellationToken cancellationToken) =>
        await db.Schedules.SingleOrDefaultAsync(s => s.Id == scheduleId, cancellationToken).ConfigureAwait(false) ?? throw PortalException.NotFound();

    private static async Task<Dictionary<Guid, string>> NamesAsync(PortalDbContext db, IEnumerable<Guid> ids, CancellationToken cancellationToken)
    {
        var list = ids.Distinct().ToList();
        return list.Count == 0
            ? []
            : await db.Users.AsNoTracking().Where(u => list.Contains(u.Id) && u.OrganisationId == db.CurrentOrganisationId)
                .ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A file name for a downloaded schedule: date and title, with only safe characters.</summary>
    internal static string PackageFileName(PortalSchedule schedule)
    {
        var title = new string([.. schedule.Title.Select(c => char.IsLetterOrDigit(c) || c is ' ' or '-' ? c : '_')]).Trim();
        return $"{schedule.Date:yyyy-MM-dd} {(title.Length > 60 ? title[..60] : title)}{ScheduleFile.Extension}";
    }

    /// <summary>The stored file address and the original name of a media item made by <see cref="AddFileAsync"/>.</summary>
    public static (string Path, string Name) FileOf(ScheduleItem item) => item switch
    {
        ImageItem i => (i.Path, i.FileName ?? string.Empty),
        VideoItem v => (v.Path, v.FileName ?? string.Empty),
        AudioItem a => (a.Path, a.FileName ?? string.Empty),
        PresentationItem p => (p.Path, p.FileName ?? string.Empty),
        _ => throw new ArgumentException("Not a media item.", nameof(item)),
    };

    /// <summary>
    /// The item for a file uploaded to the schedule (the editor gets the file's address and name back from the
    /// upload). Only addresses of portal files are accepted; saving still checks that the file is this schedule's.
    /// </summary>
    public static ScheduleItem UploadedItem(string path, string fileName) => OrganisationFiles.FileIdOf(path) is null
        ? throw PortalException.Invalid("Cantibeam cannot show this kind of file. Add pictures, videos, music, PDF or PowerPoint files.")
        : ItemFor(path, fileName ?? string.Empty);

    /// <summary>The item that shows a stored file, under the name the user knows it by (the stored path is an id).</summary>
    internal static ScheduleItem ItemFor(string path, string fileName) => ScheduleItemTypes.ForFile(path)?.Kind switch
    {
        ScheduleItemKind.Image => new ImageItem(path) { FileName = fileName },
        ScheduleItemKind.Video => new VideoItem(path) { FileName = fileName },
        ScheduleItemKind.Audio => new AudioItem(path) { FileName = fileName },
        ScheduleItemKind.Presentation => new PresentationItem(path) { FileName = fileName },
        _ => throw PortalException.Invalid("Cantibeam cannot show this kind of file. Add pictures, videos, music, PDF or PowerPoint files."),
    };

    private static string? DisplayName(ScheduleItem item, string path) => item switch
    {
        ImageItem i when i.Path == path => i.FileName,
        VideoItem v when v.Path == path => v.FileName,
        AudioItem a when a.Path == path => a.FileName,
        PresentationItem p when p.Path == path => p.FileName,
        TextItem t when t.BackgroundPath == path => t.BackgroundName,
        DesignItem d => d.NameOf(path),
        ImageGroupItem g => g.Paths.Select((p, k) => (p, k)).Where(x => x.p == path).Select(x => g.FileNames.ElementAtOrDefault(x.k)).FirstOrDefault(),
        _ => null,
    };

    private static async Task CopyLimitedAsync(Stream input, Stream output, long maxBytes, CancellationToken cancellationToken)
    {
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > maxBytes)
            {
                throw PortalException.Invalid("The file is larger than {0} MB.", maxBytes / (1024 * 1024));
            }

            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }
    }
}
