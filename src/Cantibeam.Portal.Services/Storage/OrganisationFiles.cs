using System.Globalization;
using Cantibeam.Portal.Data;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Security;
using Microsoft.Extensions.Options;

namespace Cantibeam.Portal.Services.Storage;

/// <summary>An organisation's encrypted files and their records.</summary>
public sealed class OrganisationFiles(KeyRing keys, EncryptedFileStore store, IOptions<PortalOptions> options, TimeProvider clock)
{
    /// <summary>The prefix of a media path in a portal schedule: <c>portal-file:&lt;id&gt;&lt;.ext&gt;</c>.</summary>
    public const string SchedulePathPrefix = "portal-file:";

    /// <summary>The largest upload in bytes.</summary>
    public long MaxBytes => (long)Math.Max(1, options.Value.MaxUploadMegabytes) * 1024 * 1024;

    /// <summary>
    /// Encrypts <paramref name="content"/> into the store and adds its record to <paramref name="db"/> (saved by the
    /// caller). If saving fails, call <see cref="Delete"/> with the returned id.
    /// </summary>
    public async Task<StoredFile> AddAsync(PortalDbContext db, Organisation organisation, Stream content, string fileName, string? contentType, Guid? scheduleId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(organisation);
        var record = new StoredFile
        {
            OrganisationId = organisation.Id,
            ScheduleId = scheduleId,
            FileName = SafeDisplayName(fileName),
            ContentType = string.IsNullOrWhiteSpace(contentType) || contentType.Length > 100 ? "application/octet-stream" : contentType,
            CreatedAt = clock.GetUtcNow(),
        };
        var key = keys.UnwrapDataKey(organisation.WrappedDataKey);
        var written = await store.WriteAsync(organisation.Id, key, record.Id, content, MaxBytes, cancellationToken).ConfigureAwait(false);
        record.Size = written.Size;
        record.Sha256 = written.Sha256;
        db.StoredFiles.Add(record);
        return record;
    }

    /// <summary>The decrypted content of a file, or null when it is missing.</summary>
    public Stream? Open(Organisation organisation, Guid fileId)
    {
        ArgumentNullException.ThrowIfNull(organisation);
        return store.OpenRead(organisation.Id, keys.UnwrapDataKey(organisation.WrappedDataKey), fileId);
    }

    /// <summary>Deletes a file's content (its record is removed by the caller).</summary>
    public void Delete(Guid organisationId, Guid fileId) => store.Delete(organisationId, fileId);

    /// <summary>The schedule media path of a stored file, keeping the extension so the item kind is known.</summary>
    public static string SchedulePath(StoredFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return SchedulePathPrefix + file.Id.ToString("N") + Core.Schedules.ScheduleFile.SanitiseExtension(Path.GetExtension(file.FileName));
    }

    /// <summary>The file id in a schedule media path, or null for any other path.</summary>
    public static Guid? FileIdOf(string? path)
    {
        if (path is null || !path.StartsWith(SchedulePathPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        var rest = path[SchedulePathPrefix.Length..];
        var dot = rest.IndexOf('.', StringComparison.Ordinal);
        var id = dot < 0 ? rest : rest[..dot];
        return Guid.TryParseExact(id, "N", out var guid) ? guid : null;
    }

    // A name for display only: no folders, no control characters, not too long.
    private static string SafeDisplayName(string? fileName)
    {
        var name = Path.GetFileName((fileName ?? string.Empty).Replace('\\', '/').Split('/')[^1]);
        name = new string([.. name.Where(c => !char.IsControl(c))]).Trim();
        if (name.Length == 0)
        {
            name = "file-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        }

        return name.Length <= 200 ? name : name[..(200 - Path.GetExtension(name).Length)] + Path.GetExtension(name);
    }
}
