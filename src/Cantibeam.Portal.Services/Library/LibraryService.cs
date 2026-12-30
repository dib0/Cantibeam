using Cantibeam.Core.Schedules;
using Cantibeam.Core.Storage;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Planning;
using Cantibeam.Portal.Services.Sync;
using Cantibeam.Sync.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Cantibeam.Portal.Services.Library;

/// <summary>
/// The organisation's Bible and media files and its song usage statistics, for members on the portal. The same
/// files and uses the linked apps sync. The media hold the standard presentations too: PowerPoint and PDF files
/// that are shown again and again, which a schedule takes a copy of.
/// </summary>
public sealed class LibraryService(PortalDb portal, SyncService sync, ScheduleService schedules)
{
    /// <summary>The library files of one kind that are not deleted.</summary>
    public async Task<IReadOnlyList<LibraryFileDto>> ListFilesAsync(Guid userId, LibraryFileKind kind, CancellationToken cancellationToken = default)
    {
        var organisationId = await MemberOrganisationAsync(userId, cancellationToken).ConfigureAwait(false);
        return [.. (await sync.ListFilesAsync(organisationId, kind, cancellationToken).ConfigureAwait(false)).Where(f => !f.Deleted)];
    }

    /// <summary>The standard presentations ("presentations/..."), by name.</summary>
    public async Task<IReadOnlyList<LibraryFileDto>> ListPresentationsAsync(Guid userId, CancellationToken cancellationToken = default) =>
        [.. (await ListFilesAsync(userId, LibraryFileKind.Media, cancellationToken).ConfigureAwait(false))
            .Where(f => LibraryPath.IsPresentation(f.Name) && ScheduleItemTypes.ForFile(f.Name)?.Kind == ScheduleItemKind.Presentation)];

    /// <summary>
    /// Puts a new file in the place of the standard presentation <paramref name="name"/>, whatever the new file is
    /// called: the standard presentation keeps its name, so everyone finds it where it was. Only its extension
    /// follows the new file (a PDF in the place of a PowerPoint file). Schedules that already took a copy keep
    /// theirs until someone chooses the new version there.
    /// </summary>
    public async Task<LibraryFileDto> ReplacePresentationAsync(Guid userId, string name, string fileName, Stream content, CancellationToken cancellationToken = default)
    {
        var organisationId = await MemberOrganisationAsync(userId, cancellationToken).ConfigureAwait(false);
        var files = await sync.ListFilesAsync(organisationId, LibraryFileKind.Media, cancellationToken).ConfigureAwait(false);
        if (!LibraryPath.IsPresentation(name) || !files.Any(f => !f.Deleted && f.Name == name))
        {
            throw PortalException.NotFound();
        }

        if (ScheduleItemTypes.ForFile(fileName ?? string.Empty)?.Kind != ScheduleItemKind.Presentation)
        {
            throw PortalException.Invalid("Choose a PowerPoint or PDF file.");
        }

        var extension = Path.GetExtension(fileName)!;
        var replacement = string.Equals(Path.GetExtension(name), extension, StringComparison.OrdinalIgnoreCase)
            ? name
            : LibraryName(LibraryFileKind.Media, Path.GetFileNameWithoutExtension(name) + extension.ToLowerInvariant());
        if (replacement != name && files.Any(f => !f.Deleted && string.Equals(f.Name, replacement, StringComparison.OrdinalIgnoreCase)))
        {
            // "Welcome.pdf" in the place of "Welcome.pptx" while there is a "Welcome.pdf" too: that one is another presentation.
            throw PortalException.Invalid("There is already a standard presentation called {0}. Delete that one first, or choose a file of the same kind.", replacement.Split('/')[^1]);
        }

        var entry = await sync.PutFileAsync(organisationId, LibraryFileKind.Media, replacement, content, null, cancellationToken).ConfigureAwait(false);
        if (replacement != name)
        {
            await sync.DeleteFileAsync(organisationId, LibraryFileKind.Media, name, cancellationToken).ConfigureAwait(false);
        }

        return entry;
    }

    /// <summary>
    /// Makes a presentation of a schedule a standard presentation: a copy goes to the library under the file's own
    /// name, in the place of a standard presentation of that name. The schedule keeps its file.
    /// </summary>
    public async Task<LibraryFileDto> SaveAsStandardAsync(Guid userId, Guid scheduleId, Guid fileId, CancellationToken cancellationToken = default)
    {
        var organisationId = await MemberOrganisationAsync(userId, cancellationToken).ConfigureAwait(false);
        var file = await schedules.OpenFileAsync(userId, scheduleId, fileId, cancellationToken).ConfigureAwait(false) ?? throw PortalException.NotFound();
        await using var content = file.Content;
        if (ScheduleItemTypes.ForFile(file.FileName)?.Kind != ScheduleItemKind.Presentation)
        {
            throw PortalException.Invalid("Only a PowerPoint or PDF presentation can be a standard presentation.");
        }

        return await sync.PutFileAsync(organisationId, LibraryFileKind.Media, LibraryName(LibraryFileKind.Media, file.FileName), content, null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Adds or replaces a library file. Media go in "images/", "videos/" or "presentations/" by their extension;
    /// other files are refused.
    /// </summary>
    public async Task<LibraryFileDto> UploadAsync(Guid userId, LibraryFileKind kind, string fileName, Stream content, CancellationToken cancellationToken = default)
    {
        var organisationId = await MemberOrganisationAsync(userId, cancellationToken).ConfigureAwait(false);
        var name = LibraryName(kind, fileName);
        return await sync.PutFileAsync(organisationId, kind, name, content, null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The content of a library file, or null.</summary>
    public async Task<(Stream Content, LibraryFileDto File)?> OpenAsync(Guid userId, LibraryFileKind kind, string name, CancellationToken cancellationToken = default)
    {
        var organisationId = await MemberOrganisationAsync(userId, cancellationToken).ConfigureAwait(false);
        return await sync.OpenFileAsync(organisationId, kind, name, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads a Bible from the library, for Bible passages in schedules. Throws a not-found refusal when the file
    /// is not there, and an invalid one when it cannot be read as a Bible.
    /// </summary>
    public async Task<Cantibeam.Core.Bible.Bible> LoadBibleAsync(Guid userId, string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var opened = await OpenAsync(userId, LibraryFileKind.Bible, name, cancellationToken).ConfigureAwait(false)
                     ?? throw PortalException.NotFound();
        await using var content = opened.Content;
        try
        {
            return await Cantibeam.Core.Bible.BibleLoader.LoadAsync(content, opened.File.Name, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is FormatException or System.Xml.XmlException or InvalidDataException)
        {
            throw PortalException.Invalid("The Bible {0} could not be read.", opened.File.Name);
        }
    }

    /// <summary>Deletes a library file; linked apps delete it at their next sync.</summary>
    public async Task DeleteAsync(Guid userId, LibraryFileKind kind, string name, CancellationToken cancellationToken = default)
    {
        var organisationId = await MemberOrganisationAsync(userId, cancellationToken).ConfigureAwait(false);
        if (!await sync.DeleteFileAsync(organisationId, kind, name, cancellationToken).ConfigureAwait(false))
        {
            throw PortalException.NotFound();
        }
    }

    /// <summary>The songs used in a period by all devices of the organisation, most used first (the CCLI report).</summary>
    public async Task<IReadOnlyList<SongUsageSummary>> UsageAsync(Guid userId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default)
    {
        var (db, _) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            var uses = await db.SongUses.AsNoTracking().Where(u => u.UsedAt >= from && u.UsedAt < to).ToListAsync(cancellationToken).ConfigureAwait(false);
            return SongUsageReport.Summarise(uses.Select(u => new SongUse(null, u.Title, u.Author, u.Ccli, u.Copyright, u.UsedAt)));
        }
    }

    /// <summary>The usage report as CSV (UTF-8 with byte order mark, as the desktop app makes it).</summary>
    public async Task<byte[]> UsageCsvAsync(Guid userId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default)
    {
        var summary = await UsageAsync(userId, from, to, cancellationToken).ConfigureAwait(false);
        return [.. System.Text.Encoding.UTF8.GetPreamble(), .. System.Text.Encoding.UTF8.GetBytes(SongUsageReport.ToCsv(summary))];
    }

    /// <summary>The library name of an uploaded file: refused when it cannot be a library file of that kind.</summary>
    internal static string LibraryName(LibraryFileKind kind, string? fileName)
    {
        var bare = Path.GetFileName((fileName ?? string.Empty).Replace('\\', '/').Split('/')[^1]);
        var name = kind switch
        {
            LibraryFileKind.Bible => bare,
            LibraryFileKind.Media => ScheduleItemTypes.ForFile(bare)?.Kind switch
            {
                ScheduleItemKind.Image => "images/" + bare,
                ScheduleItemKind.Video => "videos/" + bare,
                ScheduleItemKind.Presentation => LibraryPath.PresentationsFolder + "/" + bare,
                _ => throw PortalException.Invalid("Add pictures, videos or presentations to the media library."),
            },
            _ => throw PortalException.Invalid("This file name cannot be used."),
        };
        return LibraryPath.IsValid(kind, name) ? name : throw PortalException.Invalid("This file name cannot be used.");
    }

    private async Task<Guid> MemberOrganisationAsync(Guid userId, CancellationToken cancellationToken)
    {
        var (db, user) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await db.DisposeAsync().ConfigureAwait(false);
        return user.OrganisationId;
    }
}
