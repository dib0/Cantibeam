using System.ComponentModel.DataAnnotations;
using Cantibeam.Sync.Contracts;

namespace Cantibeam.Portal.Data.Entities;

/// <summary>Records of the synced library: each change gets the next number of the organisation's change counter.</summary>
public interface ISyncedRecord : IOrganisationOwned
{
    /// <summary>The organisation's <see cref="Organisation.ChangeCounter"/> at the record's last change.</summary>
    long ChangeVersion { get; set; }
}

/// <summary>A song in the organisation's library. Its id is the sync id it has on every device.</summary>
public sealed class LibrarySong : ISyncedRecord
{
    public Guid Id { get; set; }

    public Guid OrganisationId { get; set; }

    [MaxLength(400)]
    public string Title { get; set; } = string.Empty;

    [MaxLength(400)]
    public string Author { get; set; } = string.Empty;

    public string Lyrics { get; set; } = string.Empty;

    [MaxLength(50)]
    public string Ccli { get; set; } = string.Empty;

    [MaxLength(400)]
    public string Copyright { get; set; } = string.Empty;

    [MaxLength(20)]
    public string Year { get; set; } = string.Empty;

    [MaxLength(400)]
    public string Publisher { get; set; } = string.Empty;

    /// <summary>The song book, such as "Opwekking".</summary>
    [MaxLength(100)]
    public string SongBook { get; set; } = string.Empty;

    /// <summary>The number in the song book, such as "733".</summary>
    [MaxLength(20)]
    public string SongNumber { get; set; } = string.Empty;

    [MaxLength(20)]
    public string Key { get; set; } = string.Empty;

    [MaxLength(20)]
    public string Capo { get; set; } = string.Empty;

    public string Notes { get; set; } = string.Empty;

    /// <summary>Links to listen to the song or practise it, one web address per line.</summary>
    [MaxLength(1000)]
    public string Links { get; set; } = string.Empty;

    [MaxLength(400)]
    public string Sequence { get; set; } = string.Empty;

    [MaxLength(200)]
    public string? ThemeName { get; set; }

    /// <summary>Translated lyrics as a JSON object of language name to lyrics.</summary>
    public string TranslationsJson { get; set; } = "{}";

    /// <summary>When the song was last changed, on the device (or portal) that changed it.</summary>
    public DateTimeOffset Modified { get; set; }

    /// <summary>True for a deleted song, kept as a tombstone so devices delete it too.</summary>
    public bool Deleted { get; set; }

    public long ChangeVersion { get; set; }
}

/// <summary>A Bible or media file of the organisation's library; the content is a <see cref="StoredFile"/>.</summary>
public sealed class LibraryFile : ISyncedRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid OrganisationId { get; set; }

    public LibraryFileKind Kind { get; set; }

    /// <summary>The name under the kind's folder (see <see cref="LibraryPath"/>).</summary>
    [MaxLength(220)]
    public string Name { get; set; } = string.Empty;

    /// <summary>The content; null for a deleted file.</summary>
    public Guid? StoredFileId { get; set; }

    public StoredFile? StoredFile { get; set; }

    public long Size { get; set; }

    [MaxLength(64)]
    public string Sha256 { get; set; } = string.Empty;

    public DateTimeOffset Modified { get; set; }

    public bool Deleted { get; set; }

    public long ChangeVersion { get; set; }
}

/// <summary>One time a song was used, on any device of the organisation.</summary>
public sealed class SongUseRecord : ISyncedRecord
{
    /// <summary>The use's sync id.</summary>
    public Guid Id { get; set; }

    public Guid OrganisationId { get; set; }

    public Guid? SongId { get; set; }

    [MaxLength(400)]
    public string Title { get; set; } = string.Empty;

    [MaxLength(400)]
    public string Author { get; set; } = string.Empty;

    [MaxLength(50)]
    public string Ccli { get; set; } = string.Empty;

    [MaxLength(400)]
    public string Copyright { get; set; } = string.Empty;

    public DateTimeOffset UsedAt { get; set; }

    /// <summary>The app link that sent it, so it is not sent back to the same app.</summary>
    public Guid? AppLinkId { get; set; }

    public long ChangeVersion { get; set; }
}

/// <summary>
/// An encrypted file in the data directory (<c>organisations/&lt;org&gt;/files/&lt;id&gt;.bin</c>): a library file
/// or a schedule's media.
/// </summary>
public sealed class StoredFile : IOrganisationOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid OrganisationId { get; set; }

    /// <summary>The schedule the file belongs to; it is deleted with the schedule. Null for library files.</summary>
    public Guid? ScheduleId { get; set; }

    /// <summary>The name the file had when it was added (shown, never used as a path).</summary>
    [MaxLength(260)]
    public string FileName { get; set; } = string.Empty;

    [MaxLength(100)]
    public string ContentType { get; set; } = "application/octet-stream";

    public long Size { get; set; }

    [MaxLength(64)]
    public string Sha256 { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
