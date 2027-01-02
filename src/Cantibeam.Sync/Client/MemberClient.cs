using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json.Serialization.Metadata;
using Cantibeam.Sync.Contracts;

namespace Cantibeam.Sync.Client;

/// <summary>
/// The mobile app's side of the member API: what a member does on the portal's pages, from a phone. It works
/// through a <see cref="PortalClient"/> made with <see cref="MemberApi.MobileClientId"/>, which keeps the tokens.
/// Every call throws <see cref="PortalClientException"/> when it does not work; for a refusal its message is the
/// portal's reason, in the member's language.
/// </summary>
public sealed class MemberClient(PortalClient portal)
{
    private static MemberJsonContext Json => MemberJsonContext.Default;

    /// <summary>
    /// How long the mobile app waits for an ordinary answer: long enough for the portal's AI service to choose
    /// songs, which can take a minute.
    /// </summary>
    public static readonly TimeSpan MobileTimeout = TimeSpan.FromSeconds(100);

    /// <summary>A portal client for the mobile app.</summary>
    public static PortalClient ForMobile(HttpClient http, Uri portal, IPortalTokenStore tokens, TimeProvider? clock = null) =>
        new(http, portal, tokens, clock, MemberApi.MobileClientId) { RequestTimeout = MobileTimeout };

    /// <summary>The portal's address, ending in a slash.</summary>
    public Uri Portal => portal.Portal;

    /// <summary>True while the app is linked.</summary>
    public bool IsLinked => portal.IsLinked;

    public Task<MemberOverviewDto> OverviewAsync(CancellationToken cancellationToken = default) =>
        GetAsync("overview", Json.MemberOverviewDto, cancellationToken);

    public Task<MemberChoicesDto> ChoicesAsync(CancellationToken cancellationToken = default) =>
        GetAsync("choices", Json.MemberChoicesDto, cancellationToken);

    /// <summary>The schedules from <paramref name="from"/> on (all when null), by date.</summary>
    public async Task<IReadOnlyList<MemberScheduleDto>> SchedulesAsync(DateOnly? from = null, DateOnly? to = null, CancellationToken cancellationToken = default) =>
        await GetAsync("schedules" + Period(from, to), Json.ListMemberScheduleDto, cancellationToken).ConfigureAwait(false);

    public Task<MemberScheduleDetailDto> ScheduleAsync(Guid id, CancellationToken cancellationToken = default) =>
        GetAsync($"schedules/{id}", Json.MemberScheduleDetailDto, cancellationToken);

    public Task<MemberScheduleDetailDto> CreateScheduleAsync(NewScheduleRequest request, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Post, "schedules", request, Json.NewScheduleRequest, Json.MemberScheduleDetailDto, cancellationToken);

    public Task<MemberScheduleDetailDto> ChangeScheduleAsync(Guid id, ScheduleChangeRequest request, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Patch, $"schedules/{id}", request, Json.ScheduleChangeRequest, Json.MemberScheduleDetailDto, cancellationToken);

    public Task<MemberScheduleDetailDto> AddItemAsync(Guid scheduleId, NewItemRequest request, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Post, $"schedules/{scheduleId}/items", request, Json.NewItemRequest, Json.MemberScheduleDetailDto, cancellationToken);

    /// <summary>
    /// Adds a file from the phone to the end of a schedule: a picture, video, music file, PDF or presentation.
    /// </summary>
    public Task<MemberScheduleDetailDto> AddFileAsync(Guid scheduleId, string name, string? contentType, byte[] data, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        // A type the phone made up is not worth a refused request: the portal goes by the file's name anyway.
        var type = System.Net.Http.Headers.MediaTypeHeaderValue.TryParse(contentType, out var known) ? known.MediaType! : "application/octet-stream";
        return portal.SendAsync(
            () => new HttpRequestMessage(HttpMethod.Post, Api($"schedules/{scheduleId}/files?name={Uri.EscapeDataString(name ?? string.Empty)}"))
            {
                Content = PortalClient.Binary(new ByteArrayContent(data), type),
            },
            r => ReadAsync(r, Json.MemberScheduleDetailDto, cancellationToken), cancellationToken, large: true);
    }

    /// <summary>Adds a copy of a standard presentation (its file name, as in <see cref="MemberChoicesDto.Presentations"/>) to the end of a schedule.</summary>
    public Task<MemberScheduleDetailDto> AddStandardPresentationAsync(Guid scheduleId, string name, CancellationToken cancellationToken = default) =>
        AddItemAsync(scheduleId, new NewItemRequest(MemberApi.PresentationItem, Title: name), cancellationToken);

    /// <summary>
    /// Makes the presentation at <paramref name="position"/> a standard presentation, in the place of one of the same
    /// name; <paramref name="title"/> is the title shown there, so a schedule that changed meanwhile gives no other item.
    /// </summary>
    public Task<MemberScheduleDetailDto> MakeStandardAsync(Guid scheduleId, int position, string title, CancellationToken cancellationToken = default) =>
        portal.SendAsync(
            () => new HttpRequestMessage(HttpMethod.Post, Api(string.Create(CultureInfo.InvariantCulture, $"schedules/{scheduleId}/items/{position}/standard?title={Uri.EscapeDataString(title ?? string.Empty)}"))),
            r => ReadAsync(r, Json.MemberScheduleDetailDto, cancellationToken), cancellationToken);

    public Task<MemberScheduleDetailDto> MoveItemAsync(Guid scheduleId, int from, int to, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Post, $"schedules/{scheduleId}/items/move", new MoveItemRequest(from, to), Json.MoveItemRequest, Json.MemberScheduleDetailDto, cancellationToken);

    /// <summary>Removes an item; <paramref name="title"/> is the title shown there, so a schedule that changed meanwhile loses nothing else.</summary>
    public Task<MemberScheduleDetailDto> RemoveItemAsync(Guid scheduleId, int position, string title, CancellationToken cancellationToken = default) =>
        portal.SendAsync(
            () => new HttpRequestMessage(HttpMethod.Delete, Api(string.Create(CultureInfo.InvariantCulture, $"schedules/{scheduleId}/items/{position}?title={Uri.EscapeDataString(title ?? string.Empty)}"))),
            r => ReadAsync(r, Json.MemberScheduleDetailDto, cancellationToken), cancellationToken);

    public Task<MemberScheduleDetailDto> AddRoleAsync(Guid scheduleId, NewRoleRequest request, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Post, $"schedules/{scheduleId}/roles", request, Json.NewRoleRequest, Json.MemberScheduleDetailDto, cancellationToken);

    public Task RemoveRoleAsync(Guid roleId, CancellationToken cancellationToken = default) => DeleteAsync($"roles/{roleId}", cancellationToken);

    /// <summary>The member's own answer to a task of theirs: true for yes, false for no, null for nothing yet.</summary>
    public Task AnswerRoleAsync(Guid roleId, bool? accepted, CancellationToken cancellationToken = default) =>
        portal.SendAsync(() => new HttpRequestMessage(HttpMethod.Post, Api($"roles/{roleId}/answer")) { Content = JsonContent.Create(new RoleAnswerRequest(accepted), Json.RoleAnswerRequest) },
            _ => Task.FromResult(true), cancellationToken);

    /// <summary>The member's days away that are not over yet.</summary>
    public async Task<IReadOnlyList<MemberAwayDto>> AwayAsync(CancellationToken cancellationToken = default) =>
        await GetAsync("away", Json.ListMemberAwayDto, cancellationToken).ConfigureAwait(false);

    /// <summary>Notes days on which the member is away (both included); answers all of them.</summary>
    public async Task<IReadOnlyList<MemberAwayDto>> AddAwayAsync(DateOnly from, DateOnly to, string? reason = null, CancellationToken cancellationToken = default) =>
        await SendAsync(HttpMethod.Post, "away", new NewAwayRequest(from, to, reason), Json.NewAwayRequest, Json.ListMemberAwayDto, cancellationToken).ConfigureAwait(false);

    public Task RemoveAwayAsync(Guid id, CancellationToken cancellationToken = default) => DeleteAsync($"away/{id}", cancellationToken);

    /// <summary>Proposes a song of the library for a service.</summary>
    public Task<MemberScheduleDetailDto> ProposeAsync(Guid scheduleId, Guid songId, string? note = null, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Post, $"schedules/{scheduleId}/proposals", new NewProposalRequest(songId, note), Json.NewProposalRequest, Json.MemberScheduleDetailDto, cancellationToken);

    /// <summary>Adds a proposed song to the end of its schedule; the proposal then goes.</summary>
    public Task<MemberScheduleDetailDto> AcceptProposalAsync(Guid proposalId, CancellationToken cancellationToken = default) =>
        portal.SendAsync(() => new HttpRequestMessage(HttpMethod.Post, Api($"proposals/{proposalId}/accept")), r => ReadAsync(r, Json.MemberScheduleDetailDto, cancellationToken), cancellationToken);

    /// <summary>Sets a proposal aside.</summary>
    public Task RemoveProposalAsync(Guid proposalId, CancellationToken cancellationToken = default) => DeleteAsync($"proposals/{proposalId}", cancellationToken);

    /// <summary>Keeps the member's own note with a song; an empty text removes it.</summary>
    public Task<MemberSongDetailDto> SaveSongNoteAsync(Guid songId, string? text, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Put, $"songs/{songId}/note", new SongNoteRequest(text), Json.SongNoteRequest, Json.MemberSongDetailDto, cancellationToken);

    public Task<MemberScheduleDetailDto> CommentAsync(Guid scheduleId, string text, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Post, $"schedules/{scheduleId}/comments", new NewCommentRequest(text), Json.NewCommentRequest, Json.MemberScheduleDetailDto, cancellationToken);

    /// <summary>Shares a schedule as a read-only page for people without an account; one that is shared keeps its link.</summary>
    public Task<MemberScheduleDetailDto> ShareScheduleAsync(Guid scheduleId, CancellationToken cancellationToken = default) =>
        portal.SendAsync(() => new HttpRequestMessage(HttpMethod.Post, Api($"schedules/{scheduleId}/share")), r => ReadAsync(r, Json.MemberScheduleDetailDto, cancellationToken), cancellationToken);

    /// <summary>Stops sharing a schedule: its link stops working at once.</summary>
    public Task StopSharingScheduleAsync(Guid scheduleId, CancellationToken cancellationToken = default) => DeleteAsync($"schedules/{scheduleId}/share", cancellationToken);

    public Task DeleteCommentAsync(Guid commentId, CancellationToken cancellationToken = default) => DeleteAsync($"comments/{commentId}", cancellationToken);

    public async Task<IReadOnlyList<MemberNoteDto>> NotesAsync(CancellationToken cancellationToken = default) =>
        await GetAsync("notes", Json.ListMemberNoteDto, cancellationToken).ConfigureAwait(false);

    public Task SendNoteAsync(NewNoteRequest request, CancellationToken cancellationToken = default) =>
        portal.SendAsync(() => new HttpRequestMessage(HttpMethod.Post, Api("notes")) { Content = JsonContent.Create(request, Json.NewNoteRequest) }, _ => Task.FromResult(true), cancellationToken);

    public Task MarkNoteReadAsync(Guid noteId, CancellationToken cancellationToken = default) =>
        portal.SendAsync(() => new HttpRequestMessage(HttpMethod.Post, Api($"notes/{noteId}/read")), _ => Task.FromResult(true), cancellationToken);

    public Task DeleteNoteAsync(Guid noteId, CancellationToken cancellationToken = default) => DeleteAsync($"notes/{noteId}", cancellationToken);

    /// <summary>Songs found by book and number, title, author, CCLI number or words of the lyrics; the first ones for an empty query.</summary>
    public async Task<IReadOnlyList<MemberSongDto>> SongsAsync(string? query, CancellationToken cancellationToken = default) =>
        await GetAsync("songs" + (string.IsNullOrWhiteSpace(query) ? string.Empty : "?query=" + Uri.EscapeDataString(query.Trim())), Json.ListMemberSongDto, cancellationToken).ConfigureAwait(false);

    public Task<MemberSongDetailDto> SongAsync(Guid id, CancellationToken cancellationToken = default) =>
        GetAsync($"songs/{id}", Json.MemberSongDetailDto, cancellationToken);

    /// <summary>
    /// The songs of the library that fit a theme, best first, chosen by the organisation's AI service; only when the
    /// profile says the organisation has one. The answer can take a while.
    /// </summary>
    public async Task<IReadOnlyList<MemberSuggestionDto>> SuggestSongsAsync(string theme, string? extra = null, CancellationToken cancellationToken = default) =>
        await SendAsync(HttpMethod.Post, "songs/suggestions", new SongSuggestionRequest(theme, extra), Json.SongSuggestionRequest, Json.ListMemberSuggestionDto, cancellationToken).ConfigureAwait(false);

    /// <summary>How often each song was used in a period; without dates the last twelve months.</summary>
    public Task<MemberUsageDto> UsageAsync(DateOnly? from = null, DateOnly? to = null, CancellationToken cancellationToken = default) =>
        GetAsync("usage" + Period(from, to), Json.MemberUsageDto, cancellationToken);

    /// <summary>Stores the tokens of a new link (from <see cref="MobileLinker"/>).</summary>
    public Task AcceptTokensAsync(TokenResponseDto tokens, CancellationToken cancellationToken = default) => portal.AcceptTokensAsync(tokens, cancellationToken);

    /// <summary>Removes the link on the portal and forgets the token here. Forgets it also when the portal cannot be reached.</summary>
    public async Task UnlinkAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (portal.IsLinked)
            {
                await DeleteAsync("link", cancellationToken).ConfigureAwait(false);
            }
        }
        catch (PortalClientException)
        {
            // Signed out here in any case; the member can remove a stale link on the portal.
        }
        finally
        {
            await portal.ForgetAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private Uri Api(string path) => new(portal.Portal, $"api/{SyncApi.ApiVersion}/member/{path}");

    private static string Period(DateOnly? from, DateOnly? to)
    {
        var parts = new List<string>(2);
        if (from is { } first)
        {
            parts.Add("from=" + first.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        if (to is { } last)
        {
            parts.Add("to=" + last.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        return parts.Count == 0 ? string.Empty : "?" + string.Join('&', parts);
    }

    private Task<T> GetAsync<T>(string path, JsonTypeInfo<T> type, CancellationToken cancellationToken) =>
        portal.SendAsync(() => new HttpRequestMessage(HttpMethod.Get, Api(path)), r => ReadAsync(r, type, cancellationToken), cancellationToken);

    private Task<TAnswer> SendAsync<TRequest, TAnswer>(
        HttpMethod method, string path, TRequest request, JsonTypeInfo<TRequest> requestType, JsonTypeInfo<TAnswer> answerType, CancellationToken cancellationToken) =>
        portal.SendAsync(() => new HttpRequestMessage(method, Api(path)) { Content = JsonContent.Create(request, requestType) },
            r => ReadAsync(r, answerType, cancellationToken), cancellationToken);

    private async Task DeleteAsync(string path, CancellationToken cancellationToken) =>
        await portal.SendAsync(() => new HttpRequestMessage(HttpMethod.Delete, Api(path)), _ => Task.FromResult(true), cancellationToken).ConfigureAwait(false);

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, JsonTypeInfo<T> type, CancellationToken cancellationToken) =>
        await response.Content.ReadFromJsonAsync(type, cancellationToken).ConfigureAwait(false)
        ?? throw new PortalClientException(PortalFailure.Unreachable, "The portal sent an answer that could not be read.");
}
