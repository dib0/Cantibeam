using System.ComponentModel;
using System.Globalization;
using Cantibeam.Core.Bible;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;
using Cantibeam.Portal.Services.Library;
using Cantibeam.Portal.Services.Planning;
using Cantibeam.Sync.Contracts;

namespace Cantibeam.Portal.Services.Assistants;

/// <summary>A refusal or mistake, explained for the AI assistant (in English) so it can correct its request.</summary>
public sealed class AssistantException : Exception
{
    public AssistantException() { }

    public AssistantException(string message) : base(message) { }

    public AssistantException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>A song in the library.</summary>
/// <summary>A song found by search_songs; Songbook is "Opwekking 733" when the song has a book and number.</summary>
public sealed record AssistantSong(Guid Id, string Title, string Author, string Ccli, string? Songbook = null);

/// <summary>A song with its lyrics.</summary>
public sealed record AssistantSongDetail(Guid Id, string Title, string Author, string Ccli, string Copyright, string Lyrics, IReadOnlyList<string> Translations);

/// <summary>A Bible or media file in the library.</summary>
public sealed record AssistantFile(string Name, long Size, DateTimeOffset Modified);

/// <summary>How often one song was used in a period; the dates are days in UTC, as yyyy-MM-dd.</summary>
public sealed record AssistantSongUsage(string Title, string Author, string Ccli, string Copyright, int Times, string FirstUsed, string LastUsed);

/// <summary>The song statistics of a period (both days included): one line per song, most used first.</summary>
public sealed record AssistantUsageReport(string From, string To, int TotalUses, IReadOnlyList<AssistantSongUsage> Songs);

/// <summary>A schedule in a list.</summary>
public sealed record AssistantSchedule(Guid Id, string Date, string Title, string Status, int ItemCount, string? BeingEditedBy);

/// <summary>An item of a schedule; positions count from 1.</summary>
public sealed record AssistantItem(int Position, string Kind, string Title);

/// <summary>A schedule with its items.</summary>
public sealed record AssistantScheduleDetail(Guid Id, string Date, string Title, string Status, IReadOnlyList<AssistantItem> Items);

/// <summary>One item to add to a schedule; which fields count depends on <see cref="Type"/>.</summary>
public sealed record AssistantItemSpec
{
    [Description("song, bible, text, countdown or overview (the order of service: the titles of the other items).")]
    public string Type { get; init; } = string.Empty;

    [Description("For song: the id from search_songs.")]
    public Guid? SongId { get; init; }

    [Description("For song: optional name of a translation to show under the lyrics (get_song lists them).")]
    public string? Translation { get; init; }

    [Description("For song: optional verses to sing, such as '1, 3, 5' or '1-3', when the order of service names them ('Psalm 42: 1 en 3'). Leave empty for the whole song.")]
    public string? Verses { get; init; }

    [Description("For bible: the reference, such as 'John 3:16-18', 'Psalm 23' or 'Romans 8:28-9:5'.")]
    public string? Reference { get; init; }

    [Description("For bible: the Bible file name from list_bibles; may be left empty when the library has one Bible.")]
    public string? Bible { get; init; }

    [Description("For text, countdown and overview: the name in the schedule.")]
    public string? Title { get; init; }

    [Description("For text: the slide text, a blank line starts a new slide. For countdown: the text shown, {time} is replaced by the time left.")]
    public string? Text { get; init; }

    [Description("For countdown: length in minutes.")]
    public double? Minutes { get; init; }

    [Description("For countdown: count down to this time of day instead, as HH:mm.")]
    public string? Until { get; init; }
}

/// <summary>
/// What an AI assistant may do through the MCP server, always as the member who connected it and with that
/// member's rights: read the song, Bible and media library and the song statistics, add new songs, read schedules,
/// create schedules, change their date, title and status, add items and move them. It can never delete or remove
/// anything: every change keeps all existing items, songs it did not add are never changed, and there are no delete
/// operations.
/// </summary>
public sealed class AssistantPlanner(SongLibraryService songs, LibraryService library, ScheduleService schedules, TimeProvider clock)
{
    /// <summary>The most songs a search returns.</summary>
    public const int MaxSongResults = 50;

    /// <summary>The most items that can be added in one call.</summary>
    public const int MaxItemsPerCall = 50;

    /// <summary>Songs whose title, author, CCLI number or lyrics contain the query; all songs for an empty query.</summary>
    public async Task<IReadOnlyList<AssistantSong>> SearchSongsAsync(Guid userId, string? query, CancellationToken cancellationToken = default) =>
        [.. (await Guard(() => songs.SearchAsync(userId, query, cancellationToken)).ConfigureAwait(false))
            .Take(MaxSongResults).Select(s => new AssistantSong(s.Id, s.Title, s.Author, s.Ccli, s.Reference.Length == 0 ? null : s.Reference))];

    /// <summary>A song with its lyrics and the names of its translations.</summary>
    public async Task<AssistantSongDetail> GetSongAsync(Guid userId, Guid songId, CancellationToken cancellationToken = default)
    {
        var song = await Guard(() => songs.GetAsync(userId, songId, cancellationToken), $"There is no song with id {songId}.").ConfigureAwait(false);
        return new AssistantSongDetail(songId, song.Title, song.Author, song.Ccli, song.Copyright, song.Lyrics, [.. song.Translations.Keys.Order(StringComparer.Ordinal)]);
    }

    /// <summary>
    /// Adds a new song to the library; linked apps receive it at their next sync. Never changes a song that is
    /// there: a song with the same title and author is refused, with its id.
    /// </summary>
    public async Task<AssistantSongDetail> AddSongAsync(
        Guid userId, string title, string lyrics, string? author, string? ccli, string? copyright,
        IReadOnlyDictionary<string, string>? translations, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            throw new AssistantException("title is required.");
        }

        if (string.IsNullOrWhiteSpace(lyrics))
        {
            throw new AssistantException("lyrics are required.");
        }

        if (lyrics.Length > MaxLyricsLength || translations?.Values.Any(t => t?.Length > MaxLyricsLength) == true)
        {
            throw new AssistantException($"Lyrics may be at most {MaxLyricsLength} characters.");
        }

        var song = new Song
        {
            Title = title.Trim(), Author = author?.Trim() ?? string.Empty, Ccli = ccli?.Trim() ?? string.Empty,
            Copyright = copyright?.Trim() ?? string.Empty, Lyrics = NormaliseLyrics(lyrics),
        };
        foreach (var (language, text) in translations ?? new Dictionary<string, string>())
        {
            if (string.IsNullOrWhiteSpace(language) || string.IsNullOrWhiteSpace(text))
            {
                throw new AssistantException("Every translation needs a language name and lyrics.");
            }

            song.Translations[Limit(language.Trim(), 60)] = NormaliseLyrics(text);
        }

        var same = (await Guard(() => songs.SearchAsync(userId, song.Title, cancellationToken)).ConfigureAwait(false))
            .FirstOrDefault(s => string.Equals(s.Title.Trim(), song.Title, StringComparison.OrdinalIgnoreCase)
                                 && string.Equals(s.Author.Trim(), song.Author, StringComparison.OrdinalIgnoreCase));
        if (same is not null)
        {
            throw new AssistantException($"The library already has '{same.Title}'{(same.Author.Length > 0 ? $" by {same.Author}" : string.Empty)}, with id {same.Id}. Use that song; changing it is done on the portal.");
        }

        var id = await Guard(() => songs.SaveAsync(userId, song, cancellationToken)).ConfigureAwait(false);
        return await GetSongAsync(userId, id, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The longest lyrics, or translation, an assistant may add.</summary>
    public const int MaxLyricsLength = 20_000;

    /// <summary>The Bible files in the library.</summary>
    public Task<IReadOnlyList<AssistantFile>> ListBiblesAsync(Guid userId, CancellationToken cancellationToken = default) =>
        ListFilesAsync(userId, LibraryFileKind.Bible, cancellationToken);

    /// <summary>
    /// The pictures and videos in the library ("images/..." and "videos/..."). The standard presentations are left
    /// out: an assistant cannot add a presentation to a schedule.
    /// </summary>
    public async Task<IReadOnlyList<AssistantFile>> ListMediaAsync(Guid userId, CancellationToken cancellationToken = default) =>
        [.. (await ListFilesAsync(userId, LibraryFileKind.Media, cancellationToken).ConfigureAwait(false)).Where(f => !LibraryPath.IsPresentation(f.Name))];

    /// <summary>
    /// How often each song was used from <paramref name="from"/> to <paramref name="to"/> (both days included), as
    /// the Song statistics page shows it. Without dates it is the last twelve months, as on that page.
    /// </summary>
    public async Task<AssistantUsageReport> SongUsageAsync(Guid userId, DateOnly? from, DateOnly? to, CancellationToken cancellationToken = default)
    {
        var last = to ?? DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var first = from ?? last.AddYears(-1).AddDays(1);
        if (last < first)
        {
            throw new AssistantException("to must not be before from.");
        }

        if (last == DateOnly.MaxValue)
        {
            throw new AssistantException("to is too far in the future.");
        }

        var summary = await Guard(() => library.UsageAsync(userId,
            new DateTimeOffset(first.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero),
            new DateTimeOffset(last.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero), cancellationToken)).ConfigureAwait(false);
        return new AssistantUsageReport(Iso(first), Iso(last), summary.Sum(s => s.Times),
            [.. summary.Select(s => new AssistantSongUsage(s.Title, s.Author, s.Ccli, s.Copyright, s.Times, IsoDay(s.FirstUsed), IsoDay(s.LastUsed)))]);
    }

    /// <summary>The schedules from <paramref name="from"/> to <paramref name="to"/> (both optional), by date.</summary>
    public async Task<IReadOnlyList<AssistantSchedule>> ListSchedulesAsync(Guid userId, DateOnly? from, DateOnly? to, CancellationToken cancellationToken = default) =>
        [.. (await Guard(() => schedules.ListAsync(userId, from, to, cancellationToken)).ConfigureAwait(false))
            .Select(s => new AssistantSchedule(s.Id, Iso(s.Date), s.Title, Status(s.Status), s.ItemCount, s.LockedBy))];

    /// <summary>A schedule with its items in order.</summary>
    public async Task<AssistantScheduleDetail> GetScheduleAsync(Guid userId, Guid scheduleId, CancellationToken cancellationToken = default) =>
        Detail(await Guard(() => schedules.GetAsync(userId, scheduleId, cancellationToken), NoSchedule(scheduleId)).ConfigureAwait(false));

    /// <summary>
    /// Creates a schedule as a draft with the given items. Every item is checked first: if one is wrong, nothing
    /// is created and all problems are reported at once.
    /// </summary>
    public async Task<AssistantScheduleDetail> CreateScheduleAsync(
        Guid userId, DateOnly date, string title, IReadOnlyList<AssistantItemSpec>? items, CancellationToken cancellationToken = default)
    {
        var built = await BuildItemsAsync(userId, items ?? [], cancellationToken).ConfigureAwait(false);
        var id = await Guard(() => schedules.CreateAsync(userId, date, title, ScheduleStatus.Draft, cancellationToken)).ConfigureAwait(false);
        return built.Count == 0
            ? await GetScheduleAsync(userId, id, cancellationToken).ConfigureAwait(false)
            : await EditAsync(userId, id, (detail, current) => current.AddRange(built), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Changes the date, title or status (draft or final) of a schedule; what is null stays.</summary>
    public Task<AssistantScheduleDetail> UpdateScheduleAsync(
        Guid userId, Guid scheduleId, DateOnly? date, string? title, string? status, CancellationToken cancellationToken = default)
    {
        ScheduleStatus? newStatus = status is null ? null
            : status.Trim().ToLowerInvariant() switch
            {
                "draft" => ScheduleStatus.Draft,
                "final" => ScheduleStatus.Final,
                _ => throw new AssistantException("status must be draft or final."),
            };
        // Setting the status to draft is the step back itself, so it may go with a new date or title.
        return EditAsync(userId, scheduleId, (detail, _) =>
        {
            detail.Date = date ?? detail.Date;
            detail.Title = string.IsNullOrWhiteSpace(title) ? detail.Title : title.Trim();
            detail.Status = newStatus ?? detail.Status;
        }, cancellationToken, reopens: newStatus == ScheduleStatus.Draft);
    }

    /// <summary>
    /// Adds items to a schedule at <paramref name="position"/> (1 = first; null or past the end = at the end).
    /// Every item is checked first; existing items all stay.
    /// </summary>
    public async Task<AssistantScheduleDetail> AddItemsAsync(
        Guid userId, Guid scheduleId, IReadOnlyList<AssistantItemSpec>? items, int? position, CancellationToken cancellationToken = default)
    {
        if (items is not { Count: > 0 })
        {
            throw new AssistantException("Give at least one item to add.");
        }

        var built = await BuildItemsAsync(userId, items, cancellationToken).ConfigureAwait(false);
        return await EditAsync(userId, scheduleId, (_, current) =>
        {
            var at = position is null ? current.Count : Math.Clamp(position.Value - 1, 0, current.Count);
            current.InsertRange(at, built);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Moves the item at position <paramref name="from"/> to position <paramref name="to"/> (both from 1).</summary>
    public Task<AssistantScheduleDetail> MoveItemAsync(Guid userId, Guid scheduleId, int from, int to, CancellationToken cancellationToken = default) =>
        EditAsync(userId, scheduleId, (_, current) =>
        {
            if (from < 1 || from > current.Count || to < 1 || to > current.Count)
            {
                throw new AssistantException(string.Create(CultureInfo.InvariantCulture, $"Positions go from 1 to {current.Count}."));
            }

            var item = current[from - 1];
            current.RemoveAt(from - 1);
            current.Insert(to - 1, item);
        }, cancellationToken);

    /// <summary>The fields of a schedule an edit may change.</summary>
    private sealed class EditableDetail(DateOnly date, string title, ScheduleStatus status)
    {
        public DateOnly Date { get; set; } = date;

        public string Title { get; set; } = title;

        public ScheduleStatus Status { get; set; } = status;
    }

    // Takes the edit lock, applies the change and saves, then gives the lock back. Refused while someone edits the
    // schedule on the portal (the user included, whose open editor would otherwise lose the change). Whatever the
    // change did, every item the schedule had must still be there: an assistant never removes anything. A schedule
    // that is ready (final) is what the church computers show: it is refused until it is a draft again.
    private async Task<AssistantScheduleDetail> EditAsync(
        Guid userId, Guid scheduleId, Action<EditableDetail, List<ScheduleItem>> change, CancellationToken cancellationToken, bool reopens = false)
    {
        var before = await Guard(() => schedules.GetAsync(userId, scheduleId, cancellationToken), NoSchedule(scheduleId)).ConfigureAwait(false);
        if (before.LockedByMe)
        {
            throw new AssistantException("You are editing this schedule on the portal. Save or cancel there first, then try again.");
        }

        var locked = await Guard(() => schedules.AcquireLockAsync(userId, scheduleId, cancellationToken)).ConfigureAwait(false);
        if (!locked.Acquired)
        {
            throw new AssistantException($"{locked.HolderName ?? "Someone"} is editing this schedule on the portal. Try again later.");
        }

        try
        {
            var detail = await Guard(() => schedules.GetAsync(userId, scheduleId, cancellationToken)).ConfigureAwait(false);
            if (detail.Status == ScheduleStatus.Final && !reopens)
            {
                throw new AssistantException("This schedule is ready (final): the church computers may already have it. Ask the user first; when they agree, set its status to draft with update_schedule, make the change, and set it to final again only when they ask.");
            }

            var items = detail.Items.ToList();
            var editable = new EditableDetail(detail.Date, detail.Title, detail.Status);
            change(editable, items);
            if (detail.Items.Any(i => !items.Contains(i)) || items.Count < detail.Items.Count)
            {
                throw new InvalidOperationException("An assistant edit would have removed an item.");
            }

            await Guard(() => schedules.SaveAsync(userId, scheduleId, locked.Version, editable.Date, editable.Title, editable.Status, items, cancellationToken)).ConfigureAwait(false);
        }
        finally
        {
            await schedules.ReleaseLockAsync(userId, scheduleId, CancellationToken.None).ConfigureAwait(false);
        }

        return await GetScheduleAsync(userId, scheduleId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Checks and builds one item, for the mobile app (MemberPlanner), which adds items the same way. Throws
    /// <see cref="AssistantException"/> with what is wrong with it.
    /// </summary>
    internal Task<ScheduleItem> BuildItemAsync(Guid userId, AssistantItemSpec spec, CancellationToken cancellationToken) =>
        BuildItemAsync(userId, spec, new Dictionary<string, Bible>(StringComparer.OrdinalIgnoreCase), cancellationToken);

    private async Task<List<ScheduleItem>> BuildItemsAsync(Guid userId, IReadOnlyList<AssistantItemSpec> specs, CancellationToken cancellationToken)
    {
        if (specs.Count > MaxItemsPerCall)
        {
            throw new AssistantException($"Add at most {MaxItemsPerCall} items at a time.");
        }

        var items = new List<ScheduleItem>();
        var errors = new List<string>();
        var bibles = new Dictionary<string, Bible>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < specs.Count; i++)
        {
            try
            {
                items.Add(await BuildItemAsync(userId, specs[i] ?? new AssistantItemSpec(), bibles, cancellationToken).ConfigureAwait(false));
            }
            catch (AssistantException ex)
            {
                errors.Add(string.Create(CultureInfo.InvariantCulture, $"Item {i + 1}: {ex.Message}"));
            }
        }

        return errors.Count == 0 ? items : throw new AssistantException("Nothing was changed. " + string.Join(" ", errors));
    }

    private async Task<ScheduleItem> BuildItemAsync(Guid userId, AssistantItemSpec spec, Dictionary<string, Bible> bibles, CancellationToken cancellationToken)
    {
        switch (spec.Type?.Trim().ToLowerInvariant())
        {
            case "song":
            {
                var id = spec.SongId ?? throw new AssistantException("songId is required.");
                var song = await Guard(() => songs.GetAsync(userId, id, cancellationToken), $"there is no song with id {id}.").ConfigureAwait(false);
                var item = new SongItem(song);
                if (!string.IsNullOrWhiteSpace(spec.Translation))
                {
                    item.Translation = song.Translations.Keys.FirstOrDefault(k => string.Equals(k, spec.Translation.Trim(), StringComparison.OrdinalIgnoreCase))
                        ?? throw new AssistantException($"'{song.Title}' has no translation '{spec.Translation}'." +
                                                        (song.Translations.Count > 0 ? $" Translations: {string.Join(", ", song.Translations.Keys)}." : " It has no translations."));
                }

                if (!string.IsNullOrWhiteSpace(spec.Verses))
                {
                    item.Verses = Cantibeam.Core.Lyrics.VerseSelection.Parse(spec.Verses) is not null ? spec.Verses
                        : throw new AssistantException($"verses '{spec.Verses}' are not numbers such as '1, 3, 5' or '1-3'.");
                }

                return item;
            }

            case "bible":
            case "passage":
            {
                if (!BibleReferenceParser.TryParse(spec.Reference, out var reference))
                {
                    throw new AssistantException($"'{spec.Reference}' is not a Bible reference such as 'John 3:16-18'.");
                }

                var bible = await LoadBibleAsync(userId, spec.Bible, bibles, cancellationToken).ConfigureAwait(false);
                return BiblePassageItem.Create(bible, reference) ?? throw new AssistantException($"'{spec.Reference}' was not found in {bible.Name}.");
            }

            case "text":
            case "announcement":
                if (string.IsNullOrWhiteSpace(spec.Text))
                {
                    throw new AssistantException("text is required.");
                }

                return new TextItem(Limit(string.IsNullOrWhiteSpace(spec.Title) ? spec.Text.Trim().Split('\n')[0] : spec.Title.Trim(), 200), spec.Text.Trim());

            case "countdown":
            {
                TimeOnly? until = null;
                if (!string.IsNullOrWhiteSpace(spec.Until))
                {
                    until = TimeOnly.TryParseExact(spec.Until.Trim(), ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
                        ? time
                        : throw new AssistantException($"until '{spec.Until}' is not a time such as 10:00.");
                }
                else if (spec.Minutes is not (> 0 and <= 600))
                {
                    throw new AssistantException("give minutes (between 0 and 600) or until.");
                }

                var countdown = new CountdownSpec { Until = until, Duration = until is null ? TimeSpan.FromMinutes(spec.Minutes!.Value) : null };
                if (!string.IsNullOrWhiteSpace(spec.Text))
                {
                    countdown = countdown with { Text = spec.Text.Trim() };
                }

                return new CountdownItem(Limit(string.IsNullOrWhiteSpace(spec.Title) ? "Countdown" : spec.Title.Trim(), 200), countdown);
            }

            case "overview":
                return new OverviewItem(Limit(string.IsNullOrWhiteSpace(spec.Title) ? "Order of service" : spec.Title.Trim(), 200));

            default:
                throw new AssistantException("type must be song, bible, text, countdown or overview. Pictures and videos are added on the portal or in the Cantibeam app.");
        }
    }

    // The named Bible file (with or without its extension); when no name is given, the library's only Bible.
    private async Task<Bible> LoadBibleAsync(Guid userId, string? name, Dictionary<string, Bible> loaded, CancellationToken cancellationToken)
    {
        var files = await ListBiblesAsync(userId, cancellationToken).ConfigureAwait(false);
        var file = string.IsNullOrWhiteSpace(name)
            ? files.Count == 1 ? files[0] : null
            : files.FirstOrDefault(f => string.Equals(f.Name, name.Trim(), StringComparison.OrdinalIgnoreCase)
                                        || string.Equals(Path.GetFileNameWithoutExtension(f.Name), name.Trim(), StringComparison.OrdinalIgnoreCase));
        if (file is null)
        {
            throw new AssistantException(files.Count == 0
                ? "The library has no Bibles."
                : $"Choose a Bible: {string.Join(", ", files.Select(f => f.Name))}.");
        }

        if (loaded.TryGetValue(file.Name, out var cached))
        {
            return cached;
        }

        var bible = await Guard(() => library.LoadBibleAsync(userId, file.Name, cancellationToken), $"The Bible {file.Name} could not be opened.").ConfigureAwait(false);
        loaded[file.Name] = bible;
        return bible;
    }

    private async Task<IReadOnlyList<AssistantFile>> ListFilesAsync(Guid userId, LibraryFileKind kind, CancellationToken cancellationToken) =>
        [.. (await Guard(() => library.ListFilesAsync(userId, kind, cancellationToken)).ConfigureAwait(false))
            .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).Select(f => new AssistantFile(f.Name, f.Size, f.Modified))];

    private static AssistantScheduleDetail Detail(ScheduleDetail s) =>
        new(s.Id, Iso(s.Date), s.Title, Status(s.Status),
            [.. s.Items.Select((item, i) => new AssistantItem(i + 1, item.Kind.ToString().ToLowerInvariant(), item.Title))]);

    // Portal refusals become messages for the assistant, in English with their values filled in.
    private static async Task<T> Guard<T>(Func<Task<T>> call, string? notFound = null)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (PortalException ex) when (ex.Kind == PortalErrorKind.NotFound && notFound is not null)
        {
            throw new AssistantException(notFound, ex);
        }
        catch (PortalException ex)
        {
            throw new AssistantException(string.Format(CultureInfo.InvariantCulture, ex.Message, [.. ex.Arguments]), ex);
        }
    }

    private static Task<bool> Guard(Func<Task> call) => Guard(async () =>
    {
        await call().ConfigureAwait(false);
        return true;
    });

    private static string NoSchedule(Guid id) => $"There is no schedule with id {id}.";

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string IsoDay(DateTimeOffset moment) => Iso(DateOnly.FromDateTime(moment.UtcDateTime));

    private static string Status(ScheduleStatus status) => status == ScheduleStatus.Final ? "final" : "draft";

    private static string Limit(string text, int length) => text.Length <= length ? text : text[..length];

    // Line ends as the desktop editor writes them, without trailing spaces or blank lines around the lyrics.
    private static string NormaliseLyrics(string text) =>
        string.Join('\n', text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n').Select(l => l.TrimEnd())).Trim('\n');
}
