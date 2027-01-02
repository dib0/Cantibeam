using System.ComponentModel;
using System.Globalization;
using Cantibeam.Portal.Services.Assistants;
using Cantibeam.Portal.Services.Sync;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Cantibeam.Portal.Mcp;

/// <summary>
/// The tools of the portal's MCP server. Each call acts as the member who connected the AI assistant, with that
/// member's rights. The assistant can read the library, the song statistics and schedules, create schedules and add
/// to them, but it has no way to delete or remove anything.
/// </summary>
[McpServerToolType]
public sealed class PortalMcpTools(IHttpContextAccessor http, AssistantPlanner planner)
{
    public const string Instructions = """
        Cantibeam Portal is where a church plans its services. A schedule is the order of one service; the Cantibeam
        app at church shows it. These tools work in the portal of one church, as the person who connected you.
        Typical flow for an order of service:
        1. list_schedules to see what is planned; get_schedule to read one.
        2. For each song: search_songs by song book and number when given ('opwekking 733', 'psalm 42'), else by title
           (or a line of the lyrics), check a likely match with get_song. Verses named in the order of service
           ('Psalm 42: 1 en 3') go in the item's verses ('1, 3').
        3. For Bible readings: list_bibles shows the Bibles; give the reference as 'John 3:16-18'.
        4. create_schedule with the date, the title and all items in order, or add_schedule_items to an existing one.
           Use text items for announcements, prayers or the welcome when they should be on screen.
        You cannot delete schedules or remove items; ask the user to do that on the portal. Report songs you could not
        find instead of guessing. New schedules are drafts; set status final only when the user asks.
        add_song adds a song the library lacks, but only with lyrics the user gave you or asked you to add; never
        write lyrics from memory. It cannot change songs that are there.
        get_song_statistics reports how often each song was used in a period, for copyright reporting (CCLI) or to
        see what the church sings often.
        """;

    [McpServerTool(Name = "search_songs", ReadOnly = true, Idempotent = true)]
    [Description("Searches the song library by title, author, CCLI number, song book and number ('Opwekking 733') or words of the lyrics. An empty query lists songs. Returns at most 50.")]
    public Task<IReadOnlyList<AssistantSong>> SearchSongs(
        [Description("Words to look for; leave empty to list songs.")] string? query = null,
        CancellationToken cancellationToken = default) =>
        Run(user => planner.SearchSongsAsync(user, query, cancellationToken));

    [McpServerTool(Name = "get_song", ReadOnly = true, Idempotent = true)]
    [Description("Gets a song with its lyrics and the names of its translations.")]
    public Task<AssistantSongDetail> GetSong(
        [Description("The id from search_songs.")] Guid id,
        CancellationToken cancellationToken = default) =>
        Run(user => planner.GetSongAsync(user, id, cancellationToken));

    [McpServerTool(Name = "add_song", Destructive = false)]
    [Description("Adds a new song to the library; the church computers receive it at their next sync. Search first: a song with the same title and author is refused. Existing songs cannot be changed.")]
    public Task<AssistantSongDetail> AddSong(
        [Description("The title.")] string title,
        [Description("The lyrics: one line per line on screen, a blank line between slides. A line such as 'Verse 1' or 'Chorus' on its own before a block names that section.")] string lyrics,
        [Description("The author or authors.")] string? author = null,
        [Description("The CCLI song number, if known.")] string? ccli = null,
        [Description("The copyright line, if known.")] string? copyright = null,
        [Description("Optional translations: the language name (such as 'Nederlands') with its lyrics, laid out block for block like the lyrics.")] IReadOnlyDictionary<string, string>? translations = null,
        CancellationToken cancellationToken = default) =>
        Run(user => planner.AddSongAsync(user, title, lyrics, author, ccli, copyright, translations, cancellationToken));

    [McpServerTool(Name = "list_bibles", ReadOnly = true, Idempotent = true)]
    [Description("Lists the Bible files in the library, for bible items.")]
    public Task<IReadOnlyList<AssistantFile>> ListBibles(CancellationToken cancellationToken = default) =>
        Run(user => planner.ListBiblesAsync(user, cancellationToken));

    [McpServerTool(Name = "list_media", ReadOnly = true, Idempotent = true)]
    [Description("Lists the pictures (images/...) and videos (videos/...) in the library. They are shared with the church computers; adding them to a schedule is done on the portal or in the Cantibeam app.")]
    public Task<IReadOnlyList<AssistantFile>> ListMedia(CancellationToken cancellationToken = default) =>
        Run(user => planner.ListMediaAsync(user, cancellationToken));

    [McpServerTool(Name = "get_song_statistics", ReadOnly = true, Idempotent = true)]
    [Description("Reports how often each song was used in services in a period, from all linked Cantibeam apps: title, author, CCLI number, copyright, times used and the first and last day. Most used first. For copyright reporting such as CCLI, or to see what is sung often. Songs that were not used in the period are not in it.")]
    public Task<AssistantUsageReport> GetSongStatistics(
        [Description("First day, as yyyy-MM-dd; leave empty for a year before the last day.")] string? from = null,
        [Description("Last day, as yyyy-MM-dd; leave empty for today.")] string? to = null,
        CancellationToken cancellationToken = default) =>
        Run(user => planner.SongUsageAsync(user, OptionalDate(from, nameof(from)), OptionalDate(to, nameof(to)), cancellationToken));

    [McpServerTool(Name = "list_schedules", ReadOnly = true, Idempotent = true)]
    [Description("Lists the schedules by date, with their status (draft or final) and who is editing one on the portal, if anyone.")]
    public Task<IReadOnlyList<AssistantSchedule>> ListSchedules(
        [Description("First date, as yyyy-MM-dd; leave empty for all.")] string? from = null,
        [Description("Last date, as yyyy-MM-dd; leave empty for all.")] string? to = null,
        CancellationToken cancellationToken = default) =>
        Run(user => planner.ListSchedulesAsync(user, OptionalDate(from, nameof(from)), OptionalDate(to, nameof(to)), cancellationToken));

    [McpServerTool(Name = "get_schedule", ReadOnly = true, Idempotent = true)]
    [Description("Gets a schedule with its items in order (positions count from 1).")]
    public Task<AssistantScheduleDetail> GetSchedule(
        [Description("The id from list_schedules.")] Guid id,
        CancellationToken cancellationToken = default) =>
        Run(user => planner.GetScheduleAsync(user, id, cancellationToken));

    [McpServerTool(Name = "create_schedule", Destructive = false)]
    [Description("Creates a new schedule (a draft) with the items in order. Every item is checked first; if any is wrong nothing is created and all problems are listed.")]
    public Task<AssistantScheduleDetail> CreateSchedule(
        [Description("The date of the service, as yyyy-MM-dd.")] string date,
        [Description("The title, such as 'Morning service'.")] string title,
        [Description("The items in the order of the service; may be left empty and added later.")] IReadOnlyList<AssistantItemSpec>? items = null,
        CancellationToken cancellationToken = default) =>
        Run(user => planner.CreateScheduleAsync(user, Date(date, nameof(date)), title, items, cancellationToken));

    [McpServerTool(Name = "update_schedule", Destructive = false, Idempotent = true)]
    [Description("Changes the date, title or status of a schedule. What is left empty stays as it is. Refused while someone edits the schedule on the portal. A schedule that is final is changed only together with status draft.")]
    public Task<AssistantScheduleDetail> UpdateSchedule(
        [Description("The id from list_schedules.")] Guid id,
        [Description("New date, as yyyy-MM-dd.")] string? date = null,
        [Description("New title.")] string? title = null,
        [Description("draft or final. Final schedules are offered to the church computer on the day; only set it when the user asks.")] string? status = null,
        CancellationToken cancellationToken = default) =>
        Run(user => planner.UpdateScheduleAsync(user, id, OptionalDate(date, nameof(date)), title, status, cancellationToken));

    [McpServerTool(Name = "add_schedule_items", Destructive = false)]
    [Description("Adds items to a schedule; the items already there all stay. Every item is checked first; if any is wrong nothing is added and all problems are listed. Refused while someone edits the schedule on the portal, and for a schedule that is final: that one goes back to draft first, with update_schedule, when the user agrees.")]
    public Task<AssistantScheduleDetail> AddScheduleItems(
        [Description("The id from list_schedules.")] Guid id,
        [Description("The items to add, in order.")] IReadOnlyList<AssistantItemSpec> items,
        [Description("Where to insert them: 1 is at the start; leave empty to add at the end.")] int? position = null,
        CancellationToken cancellationToken = default) =>
        Run(user => planner.AddItemsAsync(user, id, items, position, cancellationToken));

    [McpServerTool(Name = "move_schedule_item", Destructive = false)]
    [Description("Moves one item of a schedule to another position. Refused while someone edits the schedule on the portal, and for a schedule that is final.")]
    public Task<AssistantScheduleDetail> MoveScheduleItem(
        [Description("The id from list_schedules.")] Guid id,
        [Description("The position of the item now (from 1).")] int from,
        [Description("The position it should get (from 1).")] int to,
        CancellationToken cancellationToken = default) =>
        Run(user => planner.MoveItemAsync(user, id, from, to, cancellationToken));

    // Runs a tool as the member behind the access token; refusals go back to the assistant as tool errors.
    private async Task<T> Run<T>(Func<Guid, Task<T>> work)
    {
        var app = http.HttpContext?.Items[McpAuthentication.PrincipalKey] as AppPrincipal
                  ?? throw new McpException("Not signed in.");
        try
        {
            return await work(app.UserId).ConfigureAwait(false);
        }
        catch (AssistantException ex)
        {
            throw new McpException(ex.Message, ex);
        }
    }

    private static DateOnly Date(string? text, string name) =>
        OptionalDate(text, name) ?? throw new McpException($"{name} is required, as yyyy-MM-dd.");

    private static DateOnly? OptionalDate(string? text, string name) =>
        string.IsNullOrWhiteSpace(text) ? null
        : DateOnly.TryParseExact(text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date
        : throw new McpException($"{name} '{text}' is not a date as yyyy-MM-dd.");
}
