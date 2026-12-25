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
            ContentType = SafeContentType(contentType),
            CreatedAt = clock.GetUtcNow(),
        };
        var key = keys.UnwrapDataKey(organisation.WrappedDataKey);
        var written = await store.WriteAsync(organisation.Id, key, record.Id, content, MaxBytes, cancellationToken).ConfigureAwait(false);
        record.Size = written.Size;
        record.Sha256 = written.Sha256;
        db.StoredFiles.Add(record);
        return record;
    }

    /// <summary>
    /// The browser's content type for a file when it is a plain media, PDF or presentation type, otherwise
    /// <c>application/octet-stream</c>. The type is served back on download, so a crafted one (such as
    /// <c>text/html</c> or <c>image/svg+xml</c>) must not be kept.
    /// </summary>
    public static string SafeContentType(string? contentType)
    {
        const string Fallback = "application/octet-stream";
        var type = contentType?.Split(';', 2)[0].Trim().ToLowerInvariant() ?? string.Empty;
        if (AllowedApplicationTypes.Contains(type))
        {
            return type;
        }

        if (type.Length > 100 || type.Contains("svg", StringComparison.Ordinal) || type.Contains("xml", StringComparison.Ordinal))
        {
            return Fallback;
        }

        var slash = type.IndexOf('/', StringComparison.Ordinal);
        var media = slash > 0 ? type[..slash] : string.Empty;
        var subtype = slash > 0 ? type[(slash + 1)..] : string.Empty;
        var plain = subtype.Length > 0 && subtype.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '+' or '-');
        return plain && media is "image" or "video" or "audio" ? type : Fallback;
    }

    private static readonly HashSet<string> AllowedApplicationTypes = new(StringComparer.Ordinal)
    {
        "application/pdf",
        "application/vnd.ms-powerpoint",
        "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        "application/vnd.oasis.opendocument.presentation",
        "application/zip",
    };

    /// <summary>
    /// Stores content that has no record of its own in <see cref="StoredFile"/> (a file shared in a chat, which the
    /// member's device already encrypted) under <paramref name="fileId"/>. Returns its size.
    /// </summary>
    public async Task<long> WriteAsync(Organisation organisation, Guid fileId, Stream content, long maxBytes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(organisation);
        var key = keys.UnwrapDataKey(organisation.WrappedDataKey);
        return (await store.WriteAsync(organisation.Id, key, fileId, content, maxBytes, cancellationToken).ConfigureAwait(false)).Size;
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
