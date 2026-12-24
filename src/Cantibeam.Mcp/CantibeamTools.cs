using System.ComponentModel;
using System.Globalization;
using Cantibeam.Core.Bible;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;
using Cantibeam.Core.Storage;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Cantibeam.Mcp;

/// <summary>A song found by search_songs; Songbook is "Opwekking 733" when the song has a book and number.</summary>
public sealed record SongMatch(long Id, string Title, string Author, string? Songbook = null);

public sealed record SongDetails(long Id, string Title, string Author, string Lyrics, string Ccli, string Copyright, string Key, string Sequence, IReadOnlyList<string> Translations);

public sealed record BibleInfo(string Name, bool IsDefault, int Books);

public sealed record PassageVerseText(int Chapter, int Verse, string Text);

public sealed record Passage(string Reference, string Bible, IReadOnlyList<PassageVerseText> Verses);

/// <summary>How often one song was used in a period; the dates are days on this computer's clock, as yyyy-MM-dd.</summary>
public sealed record SongStatistic(string Title, string Author, string Ccli, string Copyright, int Times, string FirstUsed, string LastUsed);

/// <summary>The song usage of a period (both days included): one line per song, most used first.</summary>
public sealed record SongStatistics(string From, string To, int TotalUses, IReadOnlyList<SongStatistic> Songs);

/// <summary>The tools an assistant uses to turn an order of service into a Cantibeam schedule.</summary>
[McpServerToolType]
public sealed class CantibeamTools(CantibeamLibrary library)
{
    public const string Instructions = """
        Cantibeam is church presentation software. These tools build a schedule (the order of a service) that Cantibeam opens.
        Typical flow for an order of service in a Word document:
        1. read_word_document to get its text.
        2. For each song: search_songs by title (or a line of the lyrics), check a likely match with get_song.
           If a song is not in the library and the document has its lyrics, add_song can add it; ask the user first when unsure.
        3. For each Bible reading: get_bible_passage to check the reference exists (list_bibles shows the translations).
        4. create_schedule with all items in order. Use text items for announcements, prayers or the welcome when they should be on screen.
        Report which items could not be matched instead of guessing.
        get_song_statistics reports how often each song was used in a period, for copyright reporting (CCLI) or to
        see what the church sings often.
        """;

    [McpServerTool(Name = "read_word_document", ReadOnly = true, Idempotent = true)]
    [Description("Reads the text of a Word document (.docx) on this computer, such as an order of service. Headings start with #, list items with -, table rows are cells separated by |.")]
    public async Task<string> ReadWordDocument(
        [Description("Full path of the .docx file.")] string path,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            throw new McpException("path must be the full path of a .docx file.");
        }

        if (!string.Equals(Path.GetExtension(path), ".docx", StringComparison.OrdinalIgnoreCase))
        {
            throw new McpException("Only Word documents (.docx) can be read. Save older .doc files as .docx first.");
        }

        if (!File.Exists(path))
        {
            throw new McpException($"The file '{path}' does not exist.");
        }

        try
        {
            return await WordDocumentReader.ReadAsync(path, cancellationToken);
        }
        catch (Exception ex) when (ex is InvalidDataException or System.Xml.XmlException or IOException)
        {
            throw new McpException($"The document could not be read: {ex.Message}");
        }
    }

    [McpServerTool(Name = "search_songs", ReadOnly = true, Idempotent = true)]
    [Description("Searches the song library by title, author and lyrics. The best matches come first.")]
    public async Task<IReadOnlyList<SongMatch>> SearchSongs(
        [Description("Words from the title or the lyrics, or a song book and number such as 'Opwekking 733' or 'Psalm 42'.")] string query,
        [Description("Most results to return, 1 to 100.")] int limit = 20,
        CancellationToken cancellationToken = default)
    {
        var found = await library.Songs.SearchAsync(query ?? string.Empty, Math.Clamp(limit, 1, 100), cancellationToken);
        return [.. found.Select(s => new SongMatch(s.Id, s.Title, s.Author, s.Reference.Length == 0 ? null : s.Reference))];
    }

    [McpServerTool(Name = "get_song", ReadOnly = true, Idempotent = true)]
    [Description("Gets a song with its lyrics, to check that it is the song meant. Sections are separated by blank lines.")]
    public async Task<SongDetails> GetSong(
        [Description("The song id from search_songs.")] long id,
        CancellationToken cancellationToken)
    {
        var song = await library.Songs.GetAsync(id, cancellationToken) ?? throw new McpException($"There is no song with id {id}.");
        return Details(song);
    }

    [McpServerTool(Name = "add_song", Destructive = false)]
    [Description("Adds a new song to the library and returns it with its id. Only for songs that search_songs cannot find.")]
    public async Task<SongDetails> AddSong(
        [Description("The song title.")] string title,
        [Description("The lyrics. Separate sections (verses, chorus) with a blank line; a section may start with a line such as 'Verse 1' or 'Chorus'.")] string lyrics,
        [Description("Author or composer.")] string? author = null,
        [Description("CCLI song number.")] string? ccli = null,
        [Description("Copyright line.")] string? copyright = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(lyrics))
        {
            throw new McpException("title and lyrics are required.");
        }

        var song = new Song
        {
            Title = title.Trim(),
            Lyrics = lyrics.Replace("\r\n", "\n", StringComparison.Ordinal).Trim(),
            Author = author?.Trim() ?? string.Empty,
            Ccli = ccli?.Trim() ?? string.Empty,
            Copyright = copyright?.Trim() ?? string.Empty,
        };
        await library.Songs.SaveAsync(song, cancellationToken);
        return Details(song);
    }

    [McpServerTool(Name = "get_song_statistics", ReadOnly = true, Idempotent = true)]
    [Description("Reports how often each song was shown in services in a period, as the report 'Song usage and CCLI report' in the Reports menu does: title, author, CCLI number, copyright, times used and the first and last day. Most used first. For copyright reporting such as CCLI, or to see what is sung often. Songs that were not used in the period are not in it.")]
    public async Task<SongStatistics> GetSongStatistics(
        [Description("First day, as yyyy-MM-dd; leave empty for six months before the last day.")] string? from = null,
        [Description("Last day, as yyyy-MM-dd; leave empty for today.")] string? to = null,
        CancellationToken cancellationToken = default)
    {
        var last = Day(to, nameof(to)) ?? DateTime.Today;
        var first = Day(from, nameof(from)) ?? last.AddMonths(-6);
        if (last < first)
        {
            throw new McpException("to must not be before from.");
        }

        if (last > DateTime.MaxValue.Date.AddDays(-1))
        {
            throw new McpException("to is too far in the future.");
        }

        var summary = SongUsageReport.Summarise(await library.Songs.GetUsesAsync(LocalStart(first), LocalStart(last.AddDays(1)), cancellationToken));
        return new SongStatistics(Iso(first), Iso(last), summary.Sum(s => s.Times),
            [.. summary.Select(s => new SongStatistic(s.Title, s.Author, s.Ccli, s.Copyright, s.Times, Iso(s.FirstUsed.LocalDateTime), Iso(s.LastUsed.LocalDateTime)))]);
    }

    [McpServerTool(Name = "list_bibles", ReadOnly = true, Idempotent = true)]
    [Description("Lists the Bible translations installed in Cantibeam.")]
    public async Task<IReadOnlyList<BibleInfo>> ListBibles(CancellationToken cancellationToken)
    {
        var bibles = await library.GetBiblesAsync();
        var settings = library.Settings;
        Bible? preferred = null;
        if (bibles.Bibles.Count > 0)
        {
            preferred = await ScheduleBuilder.FindBibleAsync(null, () => Task.FromResult(bibles), settings);
        }

        return [.. bibles.Bibles.Select(b => new BibleInfo(b.Name, ReferenceEquals(b, preferred), b.Books.Count))];
    }

    [McpServerTool(Name = "get_bible_passage", ReadOnly = true, Idempotent = true)]
    [Description("Looks up a Bible passage, to check a reference before adding it to a schedule. Book names may be in the Bible's own language or English.")]
    public async Task<Passage> GetBiblePassage(
        [Description("The reference, such as 'John 3:16-18', 'Psalm 23' or 'Romans 8:28-9:5'.")] string reference,
        [Description("The Bible name from list_bibles; leave empty for the default Bible.")] string? bible = null,
        CancellationToken cancellationToken = default)
    {
        var settings = library.Settings;
        try
        {
            var found = await ScheduleBuilder.FindBibleAsync(bible, library.GetBiblesAsync, settings);
            if (!BibleReferenceParser.TryParse(reference, out var parsed))
            {
                throw new McpException($"'{reference}' is not a Bible reference such as 'John 3:16-18'.");
            }

            var item = BiblePassageItem.Create(found, parsed) ?? throw new McpException($"'{reference}' was not found in {found.Name}.");
            return new Passage(item.Reference, item.BibleName, [.. item.Verses.Select(v => new PassageVerseText(v.Chapter, v.Verse, v.Text))]);
        }
        catch (ArgumentException ex)
        {
            throw new McpException(Capitalise(ex.Message));
        }
    }

    [McpServerTool(Name = "list_themes", ReadOnly = true, Idempotent = true)]
    [Description("Lists the theme names (fonts and backgrounds) that schedule items can use.")]
    public async Task<IReadOnlyList<string>> ListThemes(CancellationToken cancellationToken) =>
        [.. (await library.GetThemesAsync(cancellationToken)).Select(t => t.Name)];

    [McpServerTool(Name = "create_schedule", Destructive = false)]
    [Description("Creates a Cantibeam schedule file (.cbschedule) with the items in order and returns where it was saved. " +
                 "Every item is checked first; if any item is wrong nothing is saved and all problems are listed. Open the file in Cantibeam with File > Open.")]
    public async Task<ScheduleResult> CreateSchedule(
        [Description("Name of the schedule file, such as 'Service 2026-12-13'.")] string name,
        [Description("The items in the order of the service.")] IReadOnlyList<ScheduleItemSpec> items,
        [Description("Folder to save in (full path); leave empty for Cantibeam's schedules folder.")] string? folder = null,
        [Description("Replace a schedule with the same name.")] bool overwrite = false,
        [Description("Put pictures, videos and presentations inside the file, so it can be opened on another computer.")] bool embedMedia = false,
        CancellationToken cancellationToken = default)
    {
        string path;
        try
        {
            var directory = string.IsNullOrWhiteSpace(folder) ? library.Paths.SchedulesDirectory : folder.Trim();
            if (!Path.IsPathFullyQualified(directory))
            {
                throw new ArgumentException("folder must be a full path.");
            }

            if (!Directory.Exists(directory))
            {
                throw new ArgumentException($"the folder '{directory}' does not exist.");
            }

            path = Path.Combine(directory, ScheduleBuilder.FileNameFor(name ?? string.Empty));
        }
        catch (ArgumentException ex)
        {
            throw new McpException(Capitalise(ex.Message));
        }

        if (File.Exists(path) && !overwrite)
        {
            throw new McpException($"'{path}' already exists. Choose another name or set overwrite.");
        }

        var settings = library.Settings;
        var themes = await library.GetThemesAsync(cancellationToken);
        var (schedule, errors) = await ScheduleBuilder.BuildAsync(items ?? [], library.Songs, library.GetBiblesAsync, themes, settings, cancellationToken);
        if (errors.Count > 0)
        {
            throw new McpException("Nothing was saved. Fix these items:\n" + string.Join("\n", errors));
        }

        await ScheduleFile.SaveAsync(schedule, path, embedMedia, cancellationToken);
        var options = settings.ToSlideOptions() with { ScheduleItems = schedule.Items };
        return new ScheduleResult(path, [.. schedule.Items.Select((item, i) => new ScheduleItemResult(i + 1, item.Kind.ToString(), item.Title, item.BuildSlides(options).Count))]);
    }

    private static SongDetails Details(Song song) =>
        new(song.Id, song.Title, song.Author, song.Lyrics, song.Ccli, song.Copyright, song.Key, song.Sequence, [.. song.Translations.Keys]);

    private static DateTime? Day(string? text, string name) =>
        string.IsNullOrWhiteSpace(text) ? null
        : DateTime.TryParseExact(text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day
        : throw new McpException($"{name} '{text}' is not a date as yyyy-MM-dd.");

    // Midnight at the start of a day on this computer's clock; the usage log keeps UTC.
    private static DateTimeOffset LocalStart(DateTime day) => new(DateTime.SpecifyKind(day, DateTimeKind.Local));

    private static string Iso(DateTime day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Capitalise(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
