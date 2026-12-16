using System.Text.Json;
using Cantibeam.Ai;
using Cantibeam.Core.Lyrics;
using Cantibeam.Core.Songs;
using Cantibeam.Portal.Data;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Organisations;
using Microsoft.EntityFrameworkCore;

namespace Cantibeam.Portal.Services.Library;

/// <summary>A song in a list.</summary>
public sealed record SongListItem(Guid Id, string Title, string Author, string Ccli);

/// <summary>
/// The organisation's song library on the portal: the same songs the linked apps sync, edited with the same rules
/// as the desktop song editor (reformatting, automatic translation through the organisation's AI service).
/// </summary>
public sealed class SongLibraryService(PortalDb portal, OrganisationService organisations)
{
    /// <summary>The most songs a search returns.</summary>
    public const int SearchLimit = 200;

    /// <summary>
    /// Songs whose title, author, CCLI number or lyrics contain every word of <paramref name="query"/> (all songs, up
    /// to the limit, when empty). Songs found by title, author or CCLI number come first, then those found by their
    /// lyrics, each in title order.
    /// </summary>
    public async Task<IReadOnlyList<SongListItem>> SearchAsync(Guid userId, string? query, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var words = Words(query);
        var byName = await Matching(db, words, lyrics: false).OrderBy(s => s.Title).Take(SearchLimit)
            .Select(s => new SongListItem(s.Id, s.Title, s.Author, s.Ccli)).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (words.Length == 0 || byName.Count == SearchLimit)
        {
            return byName;
        }

        var byWords = await Matching(db, words, lyrics: true).OrderBy(s => s.Title).Take(SearchLimit)
            .Select(s => new SongListItem(s.Id, s.Title, s.Author, s.Ccli)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var ids = byName.Select(s => s.Id).ToHashSet();
        return [.. byName.Concat(byWords.Where(s => !ids.Contains(s.Id))).Take(SearchLimit)];
    }

    /// <summary>How many songs <see cref="SearchAsync"/> would find without its limit.</summary>
    public async Task<int> CountAsync(Guid userId, string? query, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        return await Matching(db, Words(query), lyrics: true).CountAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string[] Words(string? query) =>
        [.. (query ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(5)];

    private static IQueryable<LibrarySong> Matching(PortalDbContext db, string[] words, bool lyrics)
    {
        var songs = db.Songs.AsNoTracking().Where(s => !s.Deleted);
        foreach (var word in words)
        {
            var pattern = "%" + EscapeLike(word) + "%";
            songs = lyrics
                ? songs.Where(s => EF.Functions.Like(s.Title, pattern, "!") || EF.Functions.Like(s.Author, pattern, "!") || EF.Functions.Like(s.Ccli, pattern, "!") || EF.Functions.Like(s.Lyrics, pattern, "!"))
                : songs.Where(s => EF.Functions.Like(s.Title, pattern, "!") || EF.Functions.Like(s.Author, pattern, "!") || EF.Functions.Like(s.Ccli, pattern, "!"));
        }

        return songs;
    }

    /// <summary>A song with all its fields.</summary>
    public async Task<Song> GetAsync(Guid userId, Guid songId, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var song = await db.Songs.AsNoTracking().SingleOrDefaultAsync(s => s.Id == songId && !s.Deleted, cancellationToken).ConfigureAwait(false)
                   ?? throw PortalException.NotFound();
        return ToSong(song);
    }

    /// <summary>The songs with these ids that are still in the library, by id.</summary>
    public async Task<IReadOnlyDictionary<Guid, Song>> GetManyAsync(Guid userId, IReadOnlyCollection<Guid> songIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(songIds);
        if (songIds.Count == 0)
        {
            return new Dictionary<Guid, Song>();
        }

        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var found = await db.Songs.AsNoTracking().Where(s => songIds.Contains(s.Id) && !s.Deleted).ToListAsync(cancellationToken).ConfigureAwait(false);
        return found.ToDictionary(s => s.Id, ToSong);
    }

    /// <summary>
    /// Adds a song (when its <see cref="Song.SyncId"/> is empty) or updates it. Linked apps receive the change at
    /// their next sync. Returns the song's id.
    /// </summary>
    public async Task<Guid> SaveAsync(Guid userId, Song song, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(song);
        OrganisationService.RequireText(song.Title, 400, "Enter the title of the song.");
        var organisationId = await organisations.OrganisationOfAsync(userId, cancellationToken).ConfigureAwait(false);
        return await portal.RetryOnConflictAsync(organisationId, async db =>
        {
            await portal.RequireMemberAsync(db, userId, cancellationToken).ConfigureAwait(false);
            LibrarySong record;
            if (song.SyncId == Guid.Empty)
            {
                record = new LibrarySong { Id = Guid.NewGuid(), OrganisationId = organisationId };
                db.Songs.Add(record);
            }
            else
            {
                record = await db.Songs.SingleOrDefaultAsync(s => s.Id == song.SyncId && !s.Deleted, cancellationToken).ConfigureAwait(false)
                         ?? throw PortalException.NotFound();
            }

            CopyFields(song, record);
            record.Modified = portal.Now;
            var organisation = await db.Organisations.SingleAsync(o => o.Id == organisationId, cancellationToken).ConfigureAwait(false);
            record.ChangeVersion = ++organisation.ChangeCounter;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return record.Id;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Deletes a song; linked apps delete it at their next sync.</summary>
    public async Task DeleteAsync(Guid userId, Guid songId, CancellationToken cancellationToken = default)
    {
        var organisationId = await organisations.OrganisationOfAsync(userId, cancellationToken).ConfigureAwait(false);
        await portal.RetryOnConflictAsync(organisationId, async db =>
        {
            await portal.RequireMemberAsync(db, userId, cancellationToken).ConfigureAwait(false);
            var record = await db.Songs.SingleOrDefaultAsync(s => s.Id == songId && !s.Deleted, cancellationToken).ConfigureAwait(false)
                         ?? throw PortalException.NotFound();
            MarkDeleted(record, portal.Now);
            var organisation = await db.Organisations.SingleAsync(o => o.Id == organisationId, cancellationToken).ConfigureAwait(false);
            record.ChangeVersion = ++organisation.ChangeCounter;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return 0;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The desktop editor's Reformat: blocks of <paramref name="linesPerBlock"/> lines, applied to every translation too.</summary>
    public static Song Reformat(Song song, int linesPerBlock, bool firstLineIsTitle)
    {
        ArgumentNullException.ThrowIfNull(song);
        if (linesPerBlock is < LyricsFormatter.MinLines or > LyricsFormatter.MaxLines)
        {
            throw PortalException.Invalid("Choose between {0} and {1} lines.", LyricsFormatter.MinLines, LyricsFormatter.MaxLines);
        }

        var copy = song.Clone();
        copy.Lyrics = LyricsFormatter.Reformat(song.Lyrics, linesPerBlock, firstLineIsTitle);
        copy.Translations = song.Translations.ToDictionary(t => t.Key, t => LyricsFormatter.Reformat(t.Value, linesPerBlock, firstLineIsTitle), StringComparer.Ordinal);
        return copy;
    }

    /// <summary>True when the user's organisation has an AI service set up, so automatic translation can be offered.</summary>
    public async Task<bool> CanTranslateAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var organisationId = await organisations.OrganisationOfAsync(userId, cancellationToken).ConfigureAwait(false);
        return await organisations.GetAiConfigAsync(organisationId, cancellationToken).ConfigureAwait(false) is not null;
    }

    /// <summary>
    /// Translates the song's lyrics into <paramref name="language"/> (a language name such as "Dutch") with the
    /// organisation's AI service. Returns the translation; the caller adds it to the song.
    /// </summary>
    public async Task<string> TranslateAsync(Guid userId, Song song, string language, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(song);
        var target = OrganisationService.RequireText(language, 60, "Enter the language to translate into.");
        await using (var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false))
        {
            // Membership checked; the context itself is not needed.
        }

        var organisationId = await organisations.OrganisationOfAsync(userId, cancellationToken).ConfigureAwait(false);
        var config = await organisations.GetAiConfigAsync(organisationId, cancellationToken).ConfigureAwait(false)
                     ?? throw PortalException.Invalid("Automatic translation needs an AI service. An owner can set one up in the organisation settings.");
        try
        {
            return await LyricsTranslator.TranslateAsync(config, LyricsTranslator.DefaultPrompt, song.Lyrics, target, song.Title, song.Author, cancellationToken).ConfigureAwait(false);
        }
        catch (AiException ex)
        {
            throw new PortalException(PortalErrorKind.Invalid, "Translating did not work: {0}", ex.Message);
        }
    }

    internal static Song ToSong(LibrarySong s) => new()
    {
        SyncId = s.Id, Title = s.Title, Author = s.Author, Lyrics = s.Lyrics, Ccli = s.Ccli, Copyright = s.Copyright, Year = s.Year,
        Publisher = s.Publisher, Key = s.Key, Capo = s.Capo, Notes = s.Notes, Sequence = s.Sequence, ThemeName = s.ThemeName,
        Translations = ReadTranslations(s.TranslationsJson), Modified = s.Modified,
    };

    /// <summary>Copies the song's fields into the record, cut to the column sizes (a device may send anything).</summary>
    internal static void CopyFields(Song song, LibrarySong record)
    {
        record.Title = Cut(song.Title.Trim(), 400);
        record.Author = Cut(song.Author.Trim(), 400);
        record.Lyrics = song.Lyrics;
        record.Ccli = Cut(song.Ccli.Trim(), 50);
        record.Copyright = Cut(song.Copyright, 400);
        record.Year = Cut(song.Year, 20);
        record.Publisher = Cut(song.Publisher, 400);
        record.Key = Cut(song.Key, 20);
        record.Capo = Cut(song.Capo, 20);
        record.Notes = song.Notes;
        record.Sequence = Cut(song.Sequence, 400);
        record.ThemeName = song.ThemeName is null ? null : Cut(song.ThemeName, 200);
        record.TranslationsJson = JsonSerializer.Serialize(song.Translations);
        record.Deleted = false;
    }

    internal static void MarkDeleted(LibrarySong record, DateTimeOffset at)
    {
        record.Deleted = true;
        record.Modified = at;
        // A tombstone keeps only the id and time: the lyrics go.
        record.Lyrics = string.Empty;
        record.Notes = string.Empty;
        record.TranslationsJson = "{}";
    }

    internal static Dictionary<string, string> ReadTranslations(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json) is { } map
                ? new Dictionary<string, string>(map, StringComparer.Ordinal)
                : new Dictionary<string, string>(StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }

    private static string Cut(string? text, int max) => text is null ? string.Empty : text.Length <= max ? text : text[..max];

    // "!" rather than a backslash: MariaDB reads ESCAPE '\' as an unterminated string (backslash escapes the quote).
    private static string EscapeLike(string text) => text.Replace("!", "!!", StringComparison.Ordinal).Replace("%", "!%", StringComparison.Ordinal).Replace("_", "!_", StringComparison.Ordinal);

    private async Task<PortalDbContext> MemberDbAsync(Guid userId, CancellationToken cancellationToken) =>
        (await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false)).Db;
}
