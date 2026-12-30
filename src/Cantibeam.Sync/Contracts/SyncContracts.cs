using System.Text.Json;
using System.Text.Json.Serialization;
using Cantibeam.Core.Songs;
using Cantibeam.Core.Storage;

namespace Cantibeam.Sync.Contracts;

/// <summary>
/// The messages of the portal's sync API (<c>/api/v1</c>). Both sides use these records, so a change here
/// changes the protocol: only add optional members, and raise <see cref="ApiVersion"/> for anything else.
/// </summary>
public static class SyncApi
{
    /// <summary>The version in the path of every endpoint.</summary>
    public const string ApiVersion = "v1";

    /// <summary>The most records one sync call sends or returns; more come in the next call.</summary>
    public const int PageSize = 500;

    /// <summary>The OAuth client id of the Cantibeam desktop app (a public client: it has no secret).</summary>
    public const string DesktopClientId = "cantibeam-desktop";

    /// <summary>The scope a desktop app asks for.</summary>
    public const string SyncScope = "sync";
}

/// <summary>Who an app link belongs to.</summary>
/// <param name="OrganisationName">The organisation the app is linked to.</param>
/// <param name="UserName">The user who linked it.</param>
/// <param name="DeviceName">The name given to the device when it was linked.</param>
/// <param name="LinkedAt">When it was linked.</param>
public sealed record LinkInfoDto(string OrganisationName, string UserName, string DeviceName, DateTimeOffset LinkedAt);

/// <summary>A song as the sync API sends it.</summary>
public sealed record SongDto
{
    public required Guid SyncId { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Author { get; init; } = string.Empty;
    public string Lyrics { get; init; } = string.Empty;
    public string Ccli { get; init; } = string.Empty;
    public string Copyright { get; init; } = string.Empty;
    public string Year { get; init; } = string.Empty;
    public string Publisher { get; init; } = string.Empty;
    public string Key { get; init; } = string.Empty;
    public string Capo { get; init; } = string.Empty;
    public string Notes { get; init; } = string.Empty;
    public string Sequence { get; init; } = string.Empty;

    // Song book and number; null when the sender does not know these fields (an older version), which keeps them.
    public string? SongBook { get; init; }
    public string? SongNumber { get; init; }

    // Links to listen or practise, one per line; null when the sender does not know the field (an older version), which keeps them.
    public string? Links { get; init; }
    public string? ThemeName { get; init; }
    public Dictionary<string, string> Translations { get; init; } = [];
    public required DateTimeOffset Modified { get; init; }

    /// <summary>The fields of a library song (its local id is not sent).</summary>
    public static SongDto From(Song song)
    {
        ArgumentNullException.ThrowIfNull(song);
        return new SongDto
        {
            SyncId = song.SyncId, Title = song.Title, Author = song.Author, Lyrics = song.Lyrics, Ccli = song.Ccli,
            Copyright = song.Copyright, Year = song.Year, Publisher = song.Publisher, Key = song.Key, Capo = song.Capo,
            Notes = song.Notes, Sequence = song.Sequence, ThemeName = song.ThemeName, SongBook = song.SongBook, SongNumber = song.SongNumber, Links = song.Links,
            Translations = new Dictionary<string, string>(song.Translations, StringComparer.Ordinal), Modified = song.Modified,
        };
    }

    /// <summary>A library song with these fields; missing text becomes empty, so a bad message cannot put nulls in the library.</summary>
    public Song ToSong() => new()
    {
        SyncId = SyncId, Title = Title ?? string.Empty, Author = Author ?? string.Empty, Lyrics = Lyrics ?? string.Empty,
        Ccli = Ccli ?? string.Empty, Copyright = Copyright ?? string.Empty, Year = Year ?? string.Empty,
        Publisher = Publisher ?? string.Empty, Key = Key ?? string.Empty, Capo = Capo ?? string.Empty,
        Notes = Notes ?? string.Empty, Sequence = Sequence ?? string.Empty, ThemeName = ThemeName,
        SongBook = SongBook ?? string.Empty, SongNumber = SongNumber ?? string.Empty, Links = SongLinks.Clean(Links),
        Translations = Translations is null ? new(StringComparer.Ordinal) : new(Translations, StringComparer.Ordinal),
        Modified = Modified,
    };
}

/// <summary>A deleted song.</summary>
public sealed record SongDeletionDto(Guid SyncId, DateTimeOffset DeletedAt)
{
    public static SongDeletionDto From(SongTombstone tombstone)
    {
        ArgumentNullException.ThrowIfNull(tombstone);
        return new SongDeletionDto(tombstone.SyncId, tombstone.DeletedAt);
    }

    public SongTombstone ToTombstone() => new(SyncId, DeletedAt);
}

/// <summary>
/// One round of the song sync: the app sends its changes and the position (<see cref="Cursor"/>) up to which it has
/// the portal's changes; the portal answers with its changes after that position.
/// </summary>
public sealed record SongSyncRequest(long Cursor, IReadOnlyList<SongDto> Changed, IReadOnlyList<SongDeletionDto> Deleted);

/// <param name="Cursor">Send this as the cursor next time.</param>
/// <param name="Changed">Songs changed on the portal (by others) after the request's cursor.</param>
/// <param name="Deleted">Songs deleted on the portal after the request's cursor.</param>
/// <param name="More">True when there are more changes than fit in one answer: call again with the new cursor.</param>
public sealed record SongSyncResponse(long Cursor, IReadOnlyList<SongDto> Changed, IReadOnlyList<SongDeletionDto> Deleted, bool More);

/// <summary>One time a song was used.</summary>
public sealed record SongUseDto(Guid SyncId, Guid? SongSyncId, string Title, string Author, string Ccli, string Copyright, DateTimeOffset UsedAt)
{
    public static SongUseDto From(SyncedSongUse use)
    {
        ArgumentNullException.ThrowIfNull(use);
        return new SongUseDto(use.SyncId, use.SongSyncId, use.Use.Title, use.Use.Author, use.Use.Ccli, use.Use.Copyright, use.Use.UsedAt);
    }

    public SyncedSongUse ToUse() =>
        new(SyncId, SongSyncId, new SongUse(null, Title ?? string.Empty, Author ?? string.Empty, Ccli ?? string.Empty, Copyright ?? string.Empty, UsedAt));
}

/// <summary>The app's new song uses, and the position up to which it has the organisation's uses.</summary>
public sealed record UsageSyncRequest(long Cursor, IReadOnlyList<SongUseDto> Uses);

/// <param name="Cursor">Send this as the cursor next time.</param>
/// <param name="Uses">Uses noted by other devices after the request's cursor.</param>
/// <param name="More">True when more uses are waiting.</param>
public sealed record UsageSyncResponse(long Cursor, IReadOnlyList<SongUseDto> Uses, bool More);

/// <summary>The kinds of library files that are synced.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LibraryFileKind>))]
public enum LibraryFileKind
{
    /// <summary>Bible files (the "bibles" folder).</summary>
    Bible,

    /// <summary>Pictures, videos and standard presentations (the "media/images", "media/videos" and "media/presentations" folders).</summary>
    Media,
}

/// <summary>A library file on the portal.</summary>
/// <param name="Name">The path under the kind's folder, with forward slashes (<c>images/cross.png</c>).</param>
/// <param name="Size">Size in bytes.</param>
/// <param name="Sha256">The SHA-256 of the content, lower-case hex.</param>
/// <param name="Modified">When it was last changed.</param>
/// <param name="Deleted">True for a file that was deleted (kept for a while, so devices delete it too).</param>
public sealed record LibraryFileDto(string Name, long Size, string Sha256, DateTimeOffset Modified, bool Deleted);

/// <summary>The status of a schedule on the portal.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ScheduleStatus>))]
public enum ScheduleStatus
{
    /// <summary>Still being planned: not downloaded by apps on their own.</summary>
    Draft,

    /// <summary>Ready: apps offer it on its day.</summary>
    Final,
}

/// <summary>A schedule in a list.</summary>
public sealed record ScheduleSummaryDto(Guid Id, DateOnly Date, string Title, ScheduleStatus Status, DateTimeOffset Modified, int ItemCount, int Version = 0);

/// <summary>The answer of the OAuth token endpoint (RFC 6749 section 5.1).</summary>
public sealed record TokenResponseDto(
    [property: JsonPropertyName("access_token")] string AccessToken,
    [property: JsonPropertyName("token_type")] string TokenType,
    [property: JsonPropertyName("expires_in")] int ExpiresIn,
    [property: JsonPropertyName("refresh_token")] string RefreshToken);

/// <summary>An OAuth error answer (RFC 6749 section 5.2).</summary>
public sealed record TokenErrorDto(
    [property: JsonPropertyName("error")] string Error,
    [property: JsonPropertyName("error_description")] string? Description = null);

/// <summary>Source-generated JSON for every message, with the web defaults (camelCase).</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(LinkInfoDto))]
[JsonSerializable(typeof(SongSyncRequest))]
[JsonSerializable(typeof(SongSyncResponse))]
[JsonSerializable(typeof(UsageSyncRequest))]
[JsonSerializable(typeof(UsageSyncResponse))]
[JsonSerializable(typeof(List<LibraryFileDto>))]
[JsonSerializable(typeof(List<ScheduleSummaryDto>))]
[JsonSerializable(typeof(ScheduleSummaryDto))]
[JsonSerializable(typeof(TokenResponseDto))]
[JsonSerializable(typeof(TokenErrorDto))]
public sealed partial class SyncJsonContext : JsonSerializerContext;
