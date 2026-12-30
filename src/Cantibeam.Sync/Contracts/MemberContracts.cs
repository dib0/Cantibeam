using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cantibeam.Sync.Contracts;

/// <summary>
/// The messages of the portal's member API (<c>/api/v1/member</c>), which the Cantibeam mobile app uses: what a
/// member does on the portal's pages, as that member. Both sides use these records, so a change here changes the
/// protocol: only add optional members.
/// </summary>
public static class MemberApi
{
    /// <summary>The OAuth client id of the Cantibeam mobile app (a public client: it has no secret).</summary>
    public const string MobileClientId = "cantibeam-mobile";

    /// <summary>
    /// Where the portal sends the mobile app's code: an address of the app's own scheme, which the phone hands to the
    /// app (RFC 8252 section 7.1).
    /// </summary>
    public const string MobileRedirect = "cantibeam://link";

    /// <summary>The OAuth client id of a chat bridge (a public client: it has no secret).</summary>
    public const string BridgeClientId = "cantibeam-bridge";

    /// <summary>
    /// The redirect address of a chat bridge. A bridge runs on a server and has no address a browser can go to, so
    /// the portal shows the code and the member hands it to the bridge.
    /// </summary>
    public const string BridgeRedirect = "urn:ietf:wg:oauth:2.0:oob";

    /// <summary>The most songs a search returns.</summary>
    public const int MaxSongs = 50;

    /// <summary>The <see cref="NewItemRequest.Type"/> that adds a copy of a standard presentation.</summary>
    public const string PresentationItem = "presentation";

    /// <summary>The answer of a member who does a task.</summary>
    public const string Accepted = "accepted";

    /// <summary>The answer of a member who cannot do a task.</summary>
    public const string Declined = "declined";
}

/// <summary>Who uses the app.</summary>
/// <param name="Language">The language the portal uses for this member (en, nl, de, fr or es).</param>
/// <param name="HasAi">Whether the organisation has an AI service set up, so the app can offer what needs one; a portal from before that says nothing, which is no.</param>
public sealed record MemberProfileDto(Guid Id, string UserName, string OrganisationName, bool IsOwner, string Language, int LogoVersion = 0, bool HasAi = false);

/// <summary>A schedule in a list.</summary>
/// <param name="LockedBy">The name of the person editing it on the portal, if anyone.</param>
public sealed record MemberScheduleDto(Guid Id, DateOnly Date, string Title, ScheduleStatus Status, int ItemCount, string? LockedBy);

/// <summary>A task of the member in a coming service.</summary>
/// <param name="RoleId">The task itself, to answer it; null from an older portal, which knows no answers.</param>
/// <param name="Answer">What the member said to it: "" (nothing yet), "accepted" or "declined".</param>
/// <param name="Modified">When the schedule was last changed; null from an older portal.</param>
/// <param name="ChangedByMe">True when the member made the schedule's last change.</param>
public sealed record MemberTaskDto(
    Guid ScheduleId, DateOnly Date, string Title, string Role, Guid? RoleId = null, string Answer = "", DateTimeOffset? Modified = null, bool ChangedByMe = false);

/// <summary>Days on which the member is away, both included.</summary>
public sealed record MemberAwayDto(Guid Id, DateOnly From, DateOnly To, string Reason);

/// <summary>New days away.</summary>
public sealed record NewAwayRequest(DateOnly From, DateOnly To, string? Reason = null);

/// <summary>The member's answer to a task: true for yes, false for no, null for nothing yet.</summary>
public sealed record RoleAnswerRequest(bool? Accepted);

/// <summary>A song a member proposes for a service.</summary>
public sealed record MemberProposalDto(Guid Id, Guid SongId, string Title, string Author, string Reference, string ProposedBy, string Note, bool Mine);

/// <summary>Proposes a song of the library for a service.</summary>
public sealed record NewProposalRequest(Guid SongId, string? Note = null);

/// <summary>The member's own note with a song; an empty text removes it.</summary>
public sealed record SongNoteRequest(string? Text);

/// <summary>A note between two members, optionally about a schedule.</summary>
public sealed record MemberNoteDto(
    Guid Id, string AuthorName, string RecipientName, Guid? ScheduleId, string? ScheduleTitle, string Text, DateTimeOffset CreatedAt,
    bool IsRead, bool SentByMe, bool ToMe);

/// <summary>The app's first page: the coming services, the member's tasks and unread notes.</summary>
public sealed record MemberOverviewDto(
    MemberProfileDto Profile, DateOnly Today, IReadOnlyList<MemberScheduleDto> Coming, IReadOnlyList<MemberTaskDto> Tasks,
    IReadOnlyList<MemberNoteDto> UnreadNotes);

/// <summary>A part of a song, as it is sung: its name ("Verse 1"), the lines, and for each line its chords (empty when none).</summary>
public sealed record MemberSectionDto(string Title, IReadOnlyList<string> Lines, IReadOnlyList<string> Chords);

/// <summary>An item of a schedule; positions count from 1.</summary>
/// <param name="Kind">song, bible, text, countdown, overview, image, video and so on.</param>
/// <param name="Detail">A line under the title: the author of a song, the Bible of a passage.</param>
/// <param name="Text">The words of a Bible passage or an announcement; empty for other items.</param>
/// <param name="Sections">The lyrics of a song as they are sung in this service; empty for other items.</param>
/// <param name="SongId">The library song of a song item, when it is linked to one.</param>
/// <param name="CanBeStandard">True for a presentation that is not a standard presentation of the library (or no longer the same as it), so it can be made one.</param>
/// <param name="Links">The web addresses to listen to a song or practise it; null for other items and from an older portal.</param>
/// <param name="MyNote">The member's own note with the song; null when there is none.</param>
public sealed record MemberItemDto(
    int Position, string Kind, string Title, string Detail, string Text, IReadOnlyList<MemberSectionDto> Sections, Guid? SongId = null, string Key = "",
    bool CanBeStandard = false, IReadOnlyList<string>? Links = null, string? MyNote = null);

/// <summary>A task in a service and who does it.</summary>
/// <param name="Answer">What the member said to it: "" (nothing yet), "accepted" or "declined"; null from an older portal.</param>
/// <param name="Away">True when the member noted that they are away that day.</param>
public sealed record MemberRoleDto(Guid Id, string Role, Guid? UserId, string PersonName, bool Mine, string? Answer = null, bool Away = false);

/// <summary>A note on a schedule, for everyone who plans it.</summary>
public sealed record MemberCommentDto(Guid Id, string AuthorName, string Text, DateTimeOffset CreatedAt, bool Mine);

/// <summary>A schedule with everything the app shows of it.</summary>
/// <param name="ShareLink">The path of its read-only share link, when it is shared.</param>
/// <param name="Proposals">The songs members proposed for this service; null from an older portal, which has none.</param>
/// <param name="Away">The members who are away on the day of the service; null from an older portal.</param>
public sealed record MemberScheduleDetailDto(
    Guid Id, DateOnly Date, string Title, ScheduleStatus Status, string? LockedBy, DateTimeOffset Modified, string ModifiedBy,
    IReadOnlyList<MemberItemDto> Items, IReadOnlyList<MemberRoleDto> Roles, IReadOnlyList<MemberCommentDto> Comments, string? ShareLink = null,
    IReadOnlyList<MemberProposalDto>? Proposals = null, IReadOnlyList<Guid>? Away = null);

/// <summary>A member, to give a task or send a note to.</summary>
public sealed record MemberPersonDto(Guid Id, string Name);

/// <summary>What a new schedule can start from, and the Bibles for Bible passages.</summary>
/// <param name="Presentations">The file names of the standard presentations; null from a portal that has none yet (an older one).</param>
public sealed record MemberChoicesDto(
    IReadOnlyList<MemberTemplateDto> Templates, IReadOnlyList<string> Bibles, IReadOnlyList<MemberPersonDto> People, IReadOnlyList<string>? Presentations = null);

/// <summary>A template to start a schedule from.</summary>
public sealed record MemberTemplateDto(Guid Id, string Name, int ItemCount);

/// <summary>A song in a list.</summary>
/// <param name="Reference">Song book and number ("Opwekking 733"), or empty.</param>
public sealed record MemberSongDto(Guid Id, string Title, string Author, string Ccli, string Reference, DateTimeOffset? LastUsed = null);

/// <summary>A song with its lyrics.</summary>
/// <param name="Links">The web addresses to listen to the song or practise it; null from an older portal.</param>
/// <param name="MyNote">The member's own note with the song; null when there is none.</param>
/// <param name="CanNote">True when the portal keeps a member's own notes; false from an older portal.</param>
public sealed record MemberSongDetailDto(
    Guid Id, string Title, string Author, string Ccli, string Copyright, string Reference, string Key, string Capo, string Notes,
    IReadOnlyList<MemberSectionDto> Sections, IReadOnlyList<string> Translations, DateTimeOffset? LastUsed = null, IReadOnlyList<string>? Links = null,
    string? MyNote = null, bool CanNote = false);

/// <summary>How often one song was used in a period.</summary>
public sealed record MemberSongUsageDto(string Title, string Author, string Ccli, int Times, DateTimeOffset LastUsed);

/// <summary>The songs used in a period, most used first.</summary>
public sealed record MemberUsageDto(DateOnly From, DateOnly To, int TotalUses, IReadOnlyList<MemberSongUsageDto> Songs);

/// <summary>A new schedule: empty, or started from a template.</summary>
public sealed record NewScheduleRequest(DateOnly Date, string Title, Guid? TemplateId = null);

/// <summary>Changes of a schedule's date, title or status; what is null stays.</summary>
public sealed record ScheduleChangeRequest(DateOnly? Date = null, string? Title = null, ScheduleStatus? Status = null);

/// <summary>One item to add to a schedule; which fields count depends on <see cref="Type"/>.</summary>
/// <param name="Type">song, bible, text, countdown or overview; or presentation, for a copy of the standard presentation named in <see cref="Title"/>.</param>
/// <param name="Position">Where it goes (1 = first); null for the end.</param>
public sealed record NewItemRequest(
    string Type, Guid? SongId = null, string? Verses = null, string? Reference = null, string? Bible = null, string? Title = null,
    string? Text = null, double? Minutes = null, int? Position = null);

/// <summary>Moves the item at position <see cref="From"/> to position <see cref="To"/> (both from 1).</summary>
public sealed record MoveItemRequest(int From, int To);

/// <summary>A new task: for a member, or for someone without an account by name.</summary>
public sealed record NewRoleRequest(string Role, Guid? MemberId = null, string? PersonName = null);

/// <summary>A new note on a schedule.</summary>
public sealed record NewCommentRequest(string Text);

/// <summary>A new note to a member, optionally about a schedule.</summary>
public sealed record NewNoteRequest(Guid RecipientId, string Text, Guid? ScheduleId = null);

/// <summary>Asks which songs of the library fit a theme; <see cref="Extra"/> holds more wishes, such as "for children".</summary>
public sealed record SongSuggestionRequest(string Theme, string? Extra = null);

/// <summary>A song of the library that fits the theme, with the AI service's reason in the member's language.</summary>
/// <param name="Reference">Song book and number ("Opwekking 733"), or empty.</param>
public sealed record MemberSuggestionDto(Guid Id, string Title, string Author, string Reference, string Reason);

/// <summary>Why a request was refused, in the member's language.</summary>
public sealed record MemberErrorDto(string Message);

/// <summary>Source-generated JSON for every member API message, with the web defaults (camelCase).</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(MemberOverviewDto))]
[JsonSerializable(typeof(List<MemberScheduleDto>))]
[JsonSerializable(typeof(MemberScheduleDetailDto))]
[JsonSerializable(typeof(MemberChoicesDto))]
[JsonSerializable(typeof(List<MemberNoteDto>))]
[JsonSerializable(typeof(List<MemberSongDto>))]
[JsonSerializable(typeof(MemberSongDetailDto))]
[JsonSerializable(typeof(MemberUsageDto))]
[JsonSerializable(typeof(NewScheduleRequest))]
[JsonSerializable(typeof(ScheduleChangeRequest))]
[JsonSerializable(typeof(NewItemRequest))]
[JsonSerializable(typeof(MoveItemRequest))]
[JsonSerializable(typeof(NewRoleRequest))]
[JsonSerializable(typeof(NewCommentRequest))]
[JsonSerializable(typeof(NewNoteRequest))]
[JsonSerializable(typeof(SongSuggestionRequest))]
[JsonSerializable(typeof(List<MemberSuggestionDto>))]
[JsonSerializable(typeof(MemberErrorDto))]
[JsonSerializable(typeof(List<MemberAwayDto>))]
[JsonSerializable(typeof(NewAwayRequest))]
[JsonSerializable(typeof(RoleAnswerRequest))]
[JsonSerializable(typeof(NewProposalRequest))]
[JsonSerializable(typeof(SongNoteRequest))]
public sealed partial class MemberJsonContext : JsonSerializerContext;
