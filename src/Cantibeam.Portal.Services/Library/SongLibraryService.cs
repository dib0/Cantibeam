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
/// <summary>A song of the library that fits a theme, with the AI service's reason in one sentence.</summary>
public sealed record SuggestedSong(SongListItem Song, string Reason);

public sealed record SongListItem(Guid Id, string Title, string Author, string Ccli, string SongBook = "", string SongNumber = "")
{
    /// <summary>"Opwekking 733"; empty without a book and number.</summary>
    public string Reference => Song.FormatReference(SongBook, SongNumber);
}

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
    /// to the limit, when empty). Songs found by book and number ("opw 733", "ps 42") come first, then those found by
    /// title, author or CCLI number, then those found by their lyrics, each in title order.
    /// </summary>
    public async Task<IReadOnlyList<SongListItem>> SearchAsync(Guid userId, string? query, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var words = Words(query);
        var byNumber = new List<SongListItem>();
        if (SongReference.Parse(query) is { } wanted)
        {
            var number = wanted.Number;
            byNumber = [.. (await db.Songs.AsNoTracking().Where(s => !s.Deleted && s.SongNumber == number).OrderBy(s => s.SongBook).ThenBy(s => s.Title).Take(SearchLimit)
                    .Select(s => new SongListItem(s.Id, s.Title, s.Author, s.Ccli, s.SongBook, s.SongNumber)).ToListAsync(cancellationToken).ConfigureAwait(false))
                .Where(s => SongReference.BookMatches(s.SongBook, wanted.Book))];
        }

        var byName = await Matching(db, words, lyrics: false).OrderBy(s => s.Title).Take(SearchLimit)
            .Select(s => new SongListItem(s.Id, s.Title, s.Author, s.Ccli, s.SongBook, s.SongNumber)).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (byNumber.Count > 0)
        {
            var numbered = byNumber.Select(s => s.Id).ToHashSet();
            byName = [.. byNumber.Concat(byName.Where(s => !numbered.Contains(s.Id))).Take(SearchLimit)];
        }

        if (words.Length == 0 || byName.Count == SearchLimit)
        {
            return byName;
        }

        var byWords = await Matching(db, words, lyrics: true).OrderBy(s => s.Title).Take(SearchLimit)
            .Select(s => new SongListItem(s.Id, s.Title, s.Author, s.Ccli, s.SongBook, s.SongNumber)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var ids = byName.Select(s => s.Id).ToHashSet();
        return [.. byName.Concat(byWords.Where(s => !ids.Contains(s.Id))).Take(SearchLimit)];
    }

    /// <summary>The song books the library uses, most used first, for suggestions.</summary>
    public async Task<IReadOnlyList<string>> SongBooksAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var books = await db.Songs.AsNoTracking().Where(s => !s.Deleted && s.SongBook != "").GroupBy(s => s.SongBook)
            .Select(g => new { Book = g.Key, Count = g.Count() }).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. books.OrderByDescending(b => b.Count).ThenBy(b => b.Book, StringComparer.CurrentCultureIgnoreCase).Take(50).Select(b => b.Book)];
    }

    /// <summary>How many songs <see cref="SearchAsync"/> would find without its limit.</summary>
    public async Task<int> CountAsync(Guid userId, string? query, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        return await Matching(db, Words(query), lyrics: true).CountAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>When each of <paramref name="songIds"/> was last used in a service, as the linked apps reported it; songs never used are left out.</summary>
    public async Task<IReadOnlyDictionary<Guid, DateTimeOffset>> LastUsedAsync(Guid userId, IReadOnlyCollection<Guid> songIds, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var ids = songIds.Select(i => (Guid?)i).ToList();
        var uses = await db.SongUses.AsNoTracking().Where(u => ids.Contains(u.SongId)).Select(u => new { u.SongId, u.UsedAt })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return uses.GroupBy(u => u.SongId!.Value).ToDictionary(g => g.Key, g => g.Max(u => u.UsedAt));
    }

    /// <summary>Common languages for translations, each in its own name, as the desktop app names them.</summary>
    public static IReadOnlyList<string> CommonLanguages { get; } =
    [
        "English", "Nederlands", "Deutsch", "Français", "Español", "Português", "Italiano", "Polski", "Română", "Magyar",
        "Čeština", "Svenska", "Norsk", "Dansk", "Suomi", "Ελληνικά", "Русский", "Українська", "Türkçe", "العربية",
        "فارسی", "Tigrinya", "Amharic", "Kiswahili", "Bahasa Indonesia", "中文", "한국어", "日本語", "Papiamentu", "Sranantongo",
    ];

    /// <summary>
    /// The translation languages to offer: those the library already uses first (so one language keeps one name),
    /// then the common ones it does not use yet.
    /// </summary>
    public async Task<IReadOnlyList<string>> TranslationLanguagesAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var json = await db.Songs.AsNoTracking().Where(s => !s.Deleted && s.TranslationsJson != "{}").Select(s => s.TranslationsJson)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var used = json.SelectMany(j => JsonSerializer.Deserialize<Dictionary<string, string>>(j)?.Keys ?? Enumerable.Empty<string>())
            .Distinct(StringComparer.CurrentCultureIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        return [.. used, .. CommonLanguages.Where(l => !used.Contains(l, StringComparer.CurrentCultureIgnoreCase))];
    }

    /// <summary>The most songs <see cref="SimilarAsync"/> returns.</summary>
    public const int SimilarLimit = 5;

    /// <summary>
    /// Songs in the library that look like the new song <paramref name="title"/> with <paramref name="lyrics"/>, to
    /// warn before a duplicate is saved: almost the same title (ignoring case, punctuation and a typo or two), or
    /// lyrics with the same first line. Title matches come first.
    /// </summary>
    public async Task<IReadOnlyList<SongListItem>> SimilarAsync(Guid userId, string? title, string? lyrics, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var songs = db.Songs.AsNoTracking().Where(s => !s.Deleted);
        var wanted = Normalise(title);
        var found = new List<SongListItem>();
        if (wanted.Length > 0)
        {
            var all = await songs.Select(s => new SongListItem(s.Id, s.Title, s.Author, s.Ccli, s.SongBook, s.SongNumber)).ToListAsync(cancellationToken).ConfigureAwait(false);
            found.AddRange(all.Where(s => TitlesLookAlike(wanted, Normalise(s.Title))).OrderBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase).Take(SimilarLimit));
        }

        if (FirstLine(lyrics) is { Length: >= 12 } line && found.Count < SimilarLimit)
        {
            var pattern = "%" + EscapeLike(line) + "%";
            var ids = found.Select(s => s.Id).ToList();
            found.AddRange(await songs.Where(s => !ids.Contains(s.Id) && EF.Functions.Like(s.Lyrics, pattern, "!")).OrderBy(s => s.Title)
                .Take(SimilarLimit - found.Count).Select(s => new SongListItem(s.Id, s.Title, s.Author, s.Ccli, s.SongBook, s.SongNumber)).ToListAsync(cancellationToken).ConfigureAwait(false));
        }

        return found;
    }

    // Lower case letters and digits, one space between words.
    internal static string Normalise(string? text) => string.Join(' ',
        new string([.. (text ?? string.Empty).ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : ' ')]).Split(' ', StringSplitOptions.RemoveEmptyEntries));

    // The same title, one inside the other (such as "Psalm 23" and "Psalm 23 (Opwekking)"), or a typo or two apart;
    // never when their numbers differ, as with "Psalm 23" and "Psalm 24".
    internal static bool TitlesLookAlike(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0 || !Numbers(a).SequenceEqual(Numbers(b)))
        {
            return false;
        }

        if (a == b)
        {
            return true;
        }

        var (shorter, longer) = a.Length <= b.Length ? (a, b) : (b, a);
        if (shorter.Length >= 5 && shorter.Contains(' ', StringComparison.Ordinal) && (longer.StartsWith(shorter + " ", StringComparison.Ordinal) || longer.EndsWith(" " + shorter, StringComparison.Ordinal)))
        {
            return true;
        }

        return shorter.Length >= 4 && longer.Length - shorter.Length <= 2 && Distance(a, b) <= Math.Max(1, shorter.Length / 8);
    }

    private static IEnumerable<string> Numbers(string title) => title.Split(' ').Where(w => w.All(char.IsDigit));

    // The number of letters to add, remove or change to turn one text into the other (Levenshtein).
    private static int Distance(string a, string b)
    {
        var previous = Enumerable.Range(0, b.Length + 1).ToArray();
        var current = new int[b.Length + 1];
        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }

    // The first sung line: not empty and not a section name such as [Chorus].
    private static string? FirstLine(string? lyrics) => (lyrics ?? string.Empty).Split('\n')
        .Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith('['));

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
        if (SongLinks.FirstInvalid(song.Links) is { } noLink)
        {
            throw PortalException.Invalid("This is not a web address: {0}", noLink);
        }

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

    /// <summary>The organisation's own words for <see cref="CorrectWords"/>.</summary>
    public Task<(string OwnWords, string Language)> OwnWordsAsync(Guid userId, CancellationToken cancellationToken = default) => organisations.OwnWordsAsync(userId, cancellationToken);

    /// <summary>
    /// The desktop editor's Check capitals: the words of the word list (the standard list and
    /// <paramref name="ownWords"/>) written as they are in that list, in the title, the lyrics and every translation.
    /// </summary>
    /// <param name="song">The song as it is on the page.</param>
    /// <param name="ownWords">The organisation's own words, one per line.</param>
    /// <param name="language">The organisation's language, for the standard words of that language.</param>
    public static (Song Song, IReadOnlyList<WordFix> Fixes) CorrectWords(Song song, string? ownWords, string? language = null)
    {
        ArgumentNullException.ThrowIfNull(song);
        var list = new WordList(ownWords, language);
        var fixes = new List<WordFix>();
        string Corrected(string text)
        {
            var (corrected, found) = list.Correct(text);
            fixes.AddRange(found);
            return corrected;
        }

        var copy = song.Clone();
        copy.Title = Corrected(song.Title);
        copy.Lyrics = Corrected(song.Lyrics);
        copy.Translations = song.Translations.ToDictionary(t => t.Key, t => Corrected(t.Value), StringComparer.Ordinal);
        return (copy, [.. fixes.GroupBy(f => (f.From, f.To)).Select(g => new WordFix(g.Key.From, g.Key.To, g.Sum(f => f.Times))).OrderByDescending(f => f.Times).ThenBy(f => f.From, StringComparer.OrdinalIgnoreCase)]);
    }

    /// <summary>True when the user's organisation has an AI service set up, so automatic translation can be offered.</summary>
    public Task<bool> CanTranslateAsync(Guid userId, CancellationToken cancellationToken = default) => HasAiAsync(userId, cancellationToken);

    /// <summary>True when the user's organisation has an AI service set up, with its key, so what needs one can be offered.</summary>
    public async Task<bool> HasAiAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var organisationId = await organisations.OrganisationOfAsync(userId, cancellationToken).ConfigureAwait(false);
        return await organisations.GetAiConfigAsync(organisationId, cancellationToken).ConfigureAwait(false) is not null;
    }

    /// <summary>
    /// The songs of the library that fit <paramref name="theme"/>, best first, chosen by the organisation's AI service
    /// from the titles and first lines; <paramref name="extra"/> holds more wishes. The reasons are written in
    /// <paramref name="language"/> (a language code), or in the language of the request.
    /// </summary>
    public async Task<IReadOnlyList<SuggestedSong>> SuggestAsync(Guid userId, string? theme, string? extra, string? language = null, CancellationToken cancellationToken = default)
    {
        var wanted = OrganisationService.RequireText(theme, 200, "Enter the theme of the service."); // SongSuggester.MaxThemeLength
        var wishes = extra?.Trim() ?? string.Empty;
        if (wishes.Length > SongSuggester.MaxExtraLength)
        {
            throw PortalException.Invalid("Use at most {0} characters.", SongSuggester.MaxExtraLength);
        }

        List<(SongListItem Song, string Lyrics)> all;
        await using (var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false))
        {
            all = [.. (await db.Songs.AsNoTracking().Where(s => !s.Deleted).OrderBy(s => s.Title)
                    .Select(s => new { s.Id, s.Title, s.Author, s.Ccli, s.SongBook, s.SongNumber, s.Lyrics }).ToListAsync(cancellationToken).ConfigureAwait(false))
                .Select(s => (new SongListItem(s.Id, s.Title, s.Author, s.Ccli, s.SongBook, s.SongNumber), s.Lyrics))];
        }

        var organisationId = await organisations.OrganisationOfAsync(userId, cancellationToken).ConfigureAwait(false);
        if (await organisations.GetAiConfigAsync(organisationId, cancellationToken).ConfigureAwait(false) is null)
        {
            throw PortalException.Invalid("Suggesting songs needs an AI service. An owner can set one up in the organisation settings.");
        }

        if (all.Count == 0)
        {
            return [];
        }

        // Counted only now that the service is really asked.
        var config = (await organisations.UseAiAsync(organisationId, cancellationToken).ConfigureAwait(false))!;

        var code = PortalText.Normalise(language ?? PortalText.Current);
        try
        {
            var found = await SongSuggester.SuggestAsync(config, wanted, wishes, [.. all.Select(s => new SongCandidate(s.Song.Title, SongSuggester.FirstLines(s.Lyrics)))],
                PortalText.Languages.First(l => l.Code == code).Name, cancellationToken: cancellationToken).ConfigureAwait(false);
            return [.. found.Select(s => new SuggestedSong(all[s.Index].Song, s.Reason))];
        }
        catch (AiException ex)
        {
            throw new PortalException(PortalErrorKind.Invalid, "Suggesting songs did not work: {0}", ex.Message);
        }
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
        var config = await organisations.UseAiAsync(organisationId, cancellationToken).ConfigureAwait(false)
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
        SongBook = s.SongBook, SongNumber = s.SongNumber, Links = s.Links,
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
        record.SongBook = Cut(song.SongBook.Trim(), 100);
        record.SongNumber = Cut(song.SongNumber.Trim(), 20);
        record.Key = Cut(song.Key, 20);
        record.Capo = Cut(song.Capo, 20);
        record.Notes = song.Notes;
        record.Links = SongLinks.Clean(song.Links);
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
