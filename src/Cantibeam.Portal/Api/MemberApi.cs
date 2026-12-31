using System.Globalization;
using System.Text.Json.Serialization.Metadata;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Infrastructure;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Mobile;
using Cantibeam.Portal.Services.Organisations;
using Cantibeam.Portal.Services.Sync;
using Cantibeam.Sync.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Cantibeam.Portal.Api;

/// <summary>
/// The member API for the Cantibeam mobile app (<c>/api/v1/member</c>). Every call needs the app's access token as a
/// bearer token; the member and the organisation come from the token, never from the request. Only a mobile app's
/// token is accepted: a desktop app's or an AI assistant's token gets 403. A chat bridge's token works for the chat
/// calls and for unlinking itself, and gets 403 everywhere else.
/// </summary>
public static class MemberApiEndpoints
{
    private const string AppKey = "Cantibeam.Member";
    private const string LanguageKey = "Cantibeam.Member.Language";
    private const string BridgeChatPath = "/api/" + SyncApi.ApiVersion + "/member/chat";
    private const string BridgeLinkPath = "/api/" + SyncApi.ApiVersion + "/member/link";

    public static void MapMemberApi(this IEndpointRouteBuilder routes)
    {
        var api = routes.MapGroup("/api/" + SyncApi.ApiVersion + "/member")
            .WithoutStatusPages()
            .AddEndpointFilter(AuthenticateMemberAsync)
            .RequireRateLimiting(RateLimits.Api)
            .DisableAntiforgery();
        var json = MemberJsonContext.Default;

        api.MapGet("/overview", async (HttpContext http, MemberPlanner planner) =>
            Results.Json(await planner.OverviewAsync(User(http), http.RequestAborted).ConfigureAwait(false), json.MemberOverviewDto));
        api.MapGet("/choices", async (HttpContext http, MemberPlanner planner) =>
            Results.Json(await planner.ChoicesAsync(User(http), http.RequestAborted).ConfigureAwait(false), json.MemberChoicesDto));
        api.MapDelete("/link", async (HttpContext http, AppLinkService links) =>
        {
            await links.UnlinkSelfAsync(App(http), http.RequestAborted).ConfigureAwait(false);
            return Results.NoContent();
        });

        api.MapGet("/schedules", async (HttpContext http, MemberPlanner planner, [FromQuery] string? from, [FromQuery] string? to) =>
            TryOptionalDate(from, out var first) && TryOptionalDate(to, out var last)
                ? Results.Json(await planner.SchedulesAsync(User(http), first, last, http.RequestAborted).ConfigureAwait(false), json.ListMemberScheduleDto)
                : Results.BadRequest());
        api.MapPost("/schedules", async (HttpContext http, MemberPlanner planner) =>
            await ReadAsync(http, json.NewScheduleRequest).ConfigureAwait(false) is { } request
                ? Results.Json(await planner.CreateScheduleAsync(User(http), request, http.RequestAborted).ConfigureAwait(false), json.MemberScheduleDetailDto)
                : Results.BadRequest());
        api.MapGet("/schedules/{id:guid}", async (HttpContext http, Guid id, MemberPlanner planner) =>
            Results.Json(await planner.ScheduleAsync(User(http), id, http.RequestAborted).ConfigureAwait(false), json.MemberScheduleDetailDto));
        api.MapPatch("/schedules/{id:guid}", async (HttpContext http, Guid id, MemberPlanner planner) =>
            await ReadAsync(http, json.ScheduleChangeRequest).ConfigureAwait(false) is { } request
                ? Results.Json(await planner.ChangeScheduleAsync(User(http), id, request, http.RequestAborted).ConfigureAwait(false), json.MemberScheduleDetailDto)
                : Results.BadRequest());

        api.MapPost("/schedules/{id:guid}/items", async (HttpContext http, Guid id, MemberPlanner planner) =>
            await ReadAsync(http, json.NewItemRequest).ConfigureAwait(false) is { } request
                ? Results.Json(await planner.AddItemAsync(User(http), id, request, http.RequestAborted).ConfigureAwait(false), json.MemberScheduleDetailDto)
                : Results.BadRequest());
        // A file shared from the phone: the body is the file itself, its name is in the address.
        api.MapPost("/schedules/{id:guid}/files", async (HttpContext http, Guid id, MemberPlanner planner, [FromQuery] string? name) =>
            Results.Json(await planner.AddFileAsync(User(http), id, http.Request.Body, name, http.Request.ContentType, http.RequestAborted).ConfigureAwait(false), json.MemberScheduleDetailDto));
        api.MapPost("/schedules/{id:guid}/items/move", async (HttpContext http, Guid id, MemberPlanner planner) =>
            await ReadAsync(http, json.MoveItemRequest).ConfigureAwait(false) is { } request
                ? Results.Json(await planner.MoveItemAsync(User(http), id, request.From, request.To, http.RequestAborted).ConfigureAwait(false), json.MemberScheduleDetailDto)
                : Results.BadRequest());
        api.MapPost("/schedules/{id:guid}/items/{position:int}/standard", async (HttpContext http, Guid id, int position, MemberPlanner planner, [FromQuery] string? title) =>
            Results.Json(await planner.MakeStandardAsync(User(http), id, position, title, http.RequestAborted).ConfigureAwait(false), json.MemberScheduleDetailDto));
        api.MapDelete("/schedules/{id:guid}/items/{position:int}", async (HttpContext http, Guid id, int position, MemberPlanner planner, [FromQuery] string? title) =>
            Results.Json(await planner.RemoveItemAsync(User(http), id, position, title, http.RequestAborted).ConfigureAwait(false), json.MemberScheduleDetailDto));

        api.MapPost("/schedules/{id:guid}/roles", async (HttpContext http, Guid id, MemberPlanner planner) =>
            await ReadAsync(http, json.NewRoleRequest).ConfigureAwait(false) is { } request
                ? Results.Json(await planner.AddRoleAsync(User(http), id, request, http.RequestAborted).ConfigureAwait(false), json.MemberScheduleDetailDto)
                : Results.BadRequest());
        api.MapDelete("/roles/{id:guid}", async (HttpContext http, Guid id, MemberPlanner planner) =>
        {
            await planner.RemoveRoleAsync(User(http), id, http.RequestAborted).ConfigureAwait(false);
            return Results.NoContent();
        });
        // The member's own yes or no to a task.
        api.MapPost("/roles/{id:guid}/answer", async (HttpContext http, Guid id, MemberPlanner planner) =>
        {
            if (await ReadAsync(http, json.RoleAnswerRequest).ConfigureAwait(false) is not { } request)
            {
                return Results.BadRequest();
            }

            await planner.AnswerRoleAsync(User(http), id, request.Accepted, http.RequestAborted).ConfigureAwait(false);
            return Results.NoContent();
        });

        // The days on which the member is away.
        api.MapGet("/away", async (HttpContext http, MemberPlanner planner) =>
            Results.Json(await planner.AwayAsync(User(http), http.RequestAborted).ConfigureAwait(false), json.ListMemberAwayDto));
        api.MapPost("/away", async (HttpContext http, MemberPlanner planner) =>
            await ReadAsync(http, json.NewAwayRequest).ConfigureAwait(false) is { } request
                ? Results.Json(await planner.AddAwayAsync(User(http), request, http.RequestAborted).ConfigureAwait(false), json.ListMemberAwayDto)
                : Results.BadRequest());
        api.MapDelete("/away/{id:guid}", async (HttpContext http, Guid id, MemberPlanner planner) =>
        {
            await planner.RemoveAwayAsync(User(http), id, http.RequestAborted).ConfigureAwait(false);
            return Results.NoContent();
        });

        // Songs that members propose for a service.
        api.MapPost("/schedules/{id:guid}/proposals", async (HttpContext http, Guid id, MemberPlanner planner) =>
            await ReadAsync(http, json.NewProposalRequest).ConfigureAwait(false) is { } request
                ? Results.Json(await planner.ProposeAsync(User(http), id, request, http.RequestAborted).ConfigureAwait(false), json.MemberScheduleDetailDto)
                : Results.BadRequest());
        api.MapPost("/proposals/{id:guid}/accept", async (HttpContext http, Guid id, MemberPlanner planner) =>
            Results.Json(await planner.AcceptProposalAsync(User(http), id, http.RequestAborted).ConfigureAwait(false), json.MemberScheduleDetailDto));
        api.MapDelete("/proposals/{id:guid}", async (HttpContext http, Guid id, MemberPlanner planner) =>
        {
            await planner.RemoveProposalAsync(User(http), id, http.RequestAborted).ConfigureAwait(false);
            return Results.NoContent();
        });

        api.MapPost("/schedules/{id:guid}/share", async (HttpContext http, Guid id, MemberPlanner planner) =>
            Results.Json(await planner.ShareAsync(User(http), id, http.RequestAborted).ConfigureAwait(false), json.MemberScheduleDetailDto));
        api.MapDelete("/schedules/{id:guid}/share", async (HttpContext http, Guid id, MemberPlanner planner) =>
        {
            await planner.StopSharingAsync(User(http), id, http.RequestAborted).ConfigureAwait(false);
            return Results.NoContent();
        });

        api.MapPost("/schedules/{id:guid}/comments", async (HttpContext http, Guid id, MemberPlanner planner, IOptions<PortalOptions> options) =>
            await ReadAsync(http, json.NewCommentRequest).ConfigureAwait(false) is { } request
                ? Results.Json(await planner.CommentAsync(User(http), id, request.Text, PortalLink(http, options, $"schedules/{id}"), http.RequestAborted).ConfigureAwait(false), json.MemberScheduleDetailDto)
                : Results.BadRequest());
        api.MapDelete("/comments/{id:guid}", async (HttpContext http, Guid id, MemberPlanner planner) =>
        {
            await planner.DeleteCommentAsync(User(http), id, http.RequestAborted).ConfigureAwait(false);
            return Results.NoContent();
        });

        api.MapGet("/notes", async (HttpContext http, MemberPlanner planner) =>
            Results.Json(await planner.NotesAsync(User(http), http.RequestAborted).ConfigureAwait(false), json.ListMemberNoteDto));
        api.MapPost("/notes", async (HttpContext http, MemberPlanner planner, IOptions<PortalOptions> options) =>
        {
            if (await ReadAsync(http, json.NewNoteRequest).ConfigureAwait(false) is not { } request)
            {
                return Results.BadRequest();
            }

            await planner.SendNoteAsync(User(http), request, PortalLink(http, options, "notes"), http.RequestAborted).ConfigureAwait(false);
            return Results.NoContent();
        });
        api.MapPost("/notes/{id:guid}/read", async (HttpContext http, Guid id, MemberPlanner planner) =>
        {
            await planner.MarkNoteReadAsync(User(http), id, http.RequestAborted).ConfigureAwait(false);
            return Results.NoContent();
        });
        api.MapDelete("/notes/{id:guid}", async (HttpContext http, Guid id, MemberPlanner planner) =>
        {
            await planner.DeleteNoteAsync(User(http), id, http.RequestAborted).ConfigureAwait(false);
            return Results.NoContent();
        });

        api.MapGet("/songs", async (HttpContext http, MemberPlanner planner, [FromQuery] string? query) =>
            Results.Json(await planner.SongsAsync(User(http), query, http.RequestAborted).ConfigureAwait(false), json.ListMemberSongDto));
        api.MapGet("/songs/{id:guid}", async (HttpContext http, Guid id, MemberPlanner planner) =>
            Results.Json(await planner.SongAsync(User(http), id, http.RequestAborted).ConfigureAwait(false), json.MemberSongDetailDto));
        api.MapPut("/songs/{id:guid}/note", async (HttpContext http, Guid id, MemberPlanner planner) =>
            await ReadAsync(http, json.SongNoteRequest).ConfigureAwait(false) is { } request
                ? Results.Json(await planner.SaveSongNoteAsync(User(http), id, request.Text, http.RequestAborted).ConfigureAwait(false), json.MemberSongDetailDto)
                : Results.BadRequest());
        api.MapPost("/songs/suggestions", async (HttpContext http, MemberPlanner planner) =>
            await ReadAsync(http, json.SongSuggestionRequest).ConfigureAwait(false) is { } request
                ? Results.Json(await planner.SuggestSongsAsync(User(http), request, http.RequestAborted).ConfigureAwait(false), json.ListMemberSuggestionDto)
                : Results.BadRequest());

        // Chats: the same calls the portal's own chat page uses.
        ChatEndpoints.Map(api.MapGroup("/chat"), User);

        api.MapGet("/usage", async (HttpContext http, MemberPlanner planner, [FromQuery] string? from, [FromQuery] string? to) =>
            TryOptionalDate(from, out var first) && TryOptionalDate(to, out var last)
                ? Results.Json(await planner.UsageAsync(User(http), first, last, http.RequestAborted).ConfigureAwait(false), json.MemberUsageDto)
                : Results.BadRequest());
    }

    // A request body; null when it is missing or not the expected JSON.
    private static async Task<T?> ReadAsync<T>(HttpContext http, JsonTypeInfo<T> type)
        where T : class
    {
        try
        {
            return await http.Request.ReadFromJsonAsync(type, http.RequestAborted).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static bool TryOptionalDate(string? text, out DateOnly? date)
    {
        date = null;
        if (string.IsNullOrEmpty(text))
        {
            return true;
        }

        if (!DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            return false;
        }

        date = parsed;
        return true;
    }

    // An address on the portal's pages, for the e-mail about a new note.
    private static Uri PortalLink(HttpContext http, IOptions<PortalOptions> options, string path) =>
        new(options.Value.PublicBase(new Uri($"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}/")), path);

    private static AppPrincipal App(HttpContext http) => (AppPrincipal)http.Items[AppKey]!;

    private static Guid User(HttpContext http) => App(http).UserId;

    // Checks the bearer token and answers refused actions with the right status code and, for the member to read, the
    // reason in the member's language.
    internal static bool IsForBridge(HttpRequest request) =>
        request.Path.StartsWithSegments(BridgeChatPath, StringComparison.OrdinalIgnoreCase)
        || (HttpMethods.IsDelete(request.Method) && request.Path.Equals(BridgeLinkPath, StringComparison.OrdinalIgnoreCase));

    private static async ValueTask<object?> AuthenticateMemberAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var header = http.Request.Headers.Authorization.ToString();
        var token = header.StartsWith("Bearer ", StringComparison.Ordinal) ? header["Bearer ".Length..].Trim() : null;
        var app = await http.RequestServices.GetRequiredService<AppLinkService>().AuthenticateAsync(token, http.RequestAborted).ConfigureAwait(false);
        if (app is null)
        {
            http.Response.Headers.WWWAuthenticate = "Bearer error=\"invalid_token\"";
            return Results.Unauthorized();
        }

        // Only the mobile app works as a member here: a desktop app syncs, an AI assistant uses the MCP server. A chat
        // bridge was linked for the chats alone.
        if (app.Kind != AppLinkKind.Mobile && !(app.Kind == AppLinkKind.Bridge && IsForBridge(http.Request)))
        {
            http.Response.Headers.WWWAuthenticate = "Bearer error=\"insufficient_scope\"";
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        http.Items[AppKey] = app;
        try
        {
            return await next(context).ConfigureAwait(false);
        }
        catch (PortalException ex)
        {
            var status = ex.Kind switch
            {
                PortalErrorKind.NotFound => StatusCodes.Status404NotFound,
                PortalErrorKind.Forbidden => StatusCodes.Status403Forbidden,
                PortalErrorKind.Conflict => StatusCodes.Status409Conflict,
                PortalErrorKind.Unavailable => StatusCodes.Status503ServiceUnavailable,
                _ => StatusCodes.Status400BadRequest,
            };
            var language = await LanguageAsync(http, app.UserId).ConfigureAwait(false);
            return Results.Json(new MemberErrorDto(PortalText.FIn(language, ex.Message, [.. ex.Arguments])), MemberJsonContext.Default.MemberErrorDto, statusCode: status);
        }
    }

    // The member's language, for the reason of a refusal; English when even that cannot be found.
    private static async Task<string> LanguageAsync(HttpContext http, Guid userId)
    {
        if (http.Items[LanguageKey] is string known)
        {
            return known;
        }

        try
        {
            var profile = await http.RequestServices.GetRequiredService<MemberService>().GetProfileAsync(userId, http.RequestAborted).ConfigureAwait(false);
            http.Items[LanguageKey] = profile.EffectiveLanguage;
            return profile.EffectiveLanguage;
        }
        catch (PortalException)
        {
            return "en";
        }
    }
}
