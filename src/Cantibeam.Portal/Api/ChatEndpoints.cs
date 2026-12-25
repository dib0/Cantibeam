using System.Text.Json.Serialization.Metadata;
using Cantibeam.Portal.Infrastructure;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Chat;
using Cantibeam.Portal.Services.Organisations;
using Cantibeam.Sync.Contracts;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;

namespace Cantibeam.Portal.Api;

/// <summary>
/// The chat API, mapped twice with the same calls: at <see cref="WebPath"/> for the portal's own chat page (the
/// signed-in browser, with the page's antiforgery token on every change) and under the member API for the mobile
/// app (its access token). The chat page is drawn by a script in the browser rather than by the server, because
/// messages are decrypted there and must not pass through the server on their way to the screen.
/// </summary>
public static class ChatEndpoints
{
    /// <summary>Where the chat page's script finds the API.</summary>
    public const string WebPath = "/chat/api";

    public static void MapChatApi(this IEndpointRouteBuilder routes)
    {
        // The token is checked in the filter, from the header; the built-in check only reads form posts.
        var web = routes.MapGroup(WebPath).RequireAuthorization().WithoutStatusPages().DisableAntiforgery()
            .AddEndpointFilter(CheckWebAsync).RequireRateLimiting(RateLimits.Api);
        Map(web, http => CurrentUser.IdOf(http.User)!.Value);
    }

    /// <summary>Maps the chat calls onto <paramref name="api"/>; <paramref name="user"/> says who is asking.</summary>
    internal static void Map(RouteGroupBuilder api, Func<HttpContext, Guid> user)
    {
        var json = ChatJsonContext.Default;

        api.MapGet("/me", async (HttpContext http, ChatService chat) =>
            Results.Json(await chat.AccountAsync(user(http), http.RequestAborted).ConfigureAwait(false), json.ChatAccountDto));
        api.MapPut("/identity", async (HttpContext http, ChatService chat) =>
            await ReadAsync(http, json.SetIdentityRequest).ConfigureAwait(false) is { } request
                ? Results.Json(await chat.SetIdentityAsync(user(http), request, http.RequestAborted).ConfigureAwait(false), json.ChatAccountDto)
                : Results.BadRequest());
        api.MapPut("/name", async (HttpContext http, ChatService chat) =>
        {
            if (await ReadAsync(http, json.ChatNameRequest).ConfigureAwait(false) is not { } request)
            {
                return Results.BadRequest();
            }

            await chat.SetNameAsync(user(http), request.Name, http.RequestAborted).ConfigureAwait(false);
            return Results.NoContent();
        });
        api.MapPut("/photo", async (HttpContext http, ChatService chat) =>
            Results.Json(await chat.AccountWithPhotoAsync(user(http), http.Request.Body, http.RequestAborted).ConfigureAwait(false), json.ChatAccountDto));
        api.MapDelete("/photo", async (HttpContext http, ChatService chat) =>
        {
            await chat.RemovePhotoAsync(user(http), http.RequestAborted).ConfigureAwait(false);
            return Results.NoContent();
        });
        api.MapGet("/photo/{userId:guid}", async (HttpContext http, Guid userId, ChatService chat) =>
        {
            if (await chat.PhotoAsync(user(http), userId, http.RequestAborted).ConfigureAwait(false) is not { } photo)
            {
                return Results.NotFound();
            }

            // The address carries the photo's version, so the device may keep it; never a shared cache.
            http.Response.Headers.CacheControl = "private, max-age=604800";
            return Results.Bytes(photo.Data, photo.ContentType);
        });
        // The organisation's logo sits here too: a small picture every member sees, like the profile photos.
        api.MapGet("/logo", async (HttpContext http, OrganisationService organisations) =>
        {
            if (await organisations.LogoAsync(user(http), http.RequestAborted).ConfigureAwait(false) is not { } logo)
            {
                return Results.NotFound();
            }

            http.Response.Headers.CacheControl = "private, max-age=604800";
            return Results.Bytes(logo.Data, logo.ContentType);
        });
        api.MapPut("/logo", async (HttpContext http, OrganisationService organisations) =>
        {
            await organisations.SetLogoAsync(user(http), http.Request.Body, http.RequestAborted).ConfigureAwait(false);
            return Results.NoContent();
        });
        api.MapPut("/blocks/{userId:guid}", async (HttpContext http, Guid userId, ChatSafety safety) =>
        {
            await safety.BlockAsync(user(http), userId, http.RequestAborted).ConfigureAwait(false);
            return Results.NoContent();
        });
        api.MapDelete("/blocks/{userId:guid}", async (HttpContext http, Guid userId, ChatSafety safety) =>
        {
            await safety.UnblockAsync(user(http), userId, http.RequestAborted).ConfigureAwait(false);
            return Results.NoContent();
        });
        api.MapPost("/reports", async (HttpContext http, ChatSafety safety) =>
        {
            if (await ReadAsync(http, json.ChatReportRequest).ConfigureAwait(false) is not { } request)
            {
                return Results.BadRequest();
            }

            await safety.ReportAsync(user(http), request, new Uri($"{http.Request.Scheme}://{http.Request.Host}/"), http.RequestAborted).ConfigureAwait(false);
            return Results.NoContent();
        });
        api.MapGet("/choices", async (HttpContext http, ChatService chat) =>
            Results.Json(await chat.ChoicesAsync(user(http), http.RequestAborted).ConfigureAwait(false), json.ChatChoicesDto));

        api.MapGet("/conversations", async (HttpContext http, ChatService chat) =>
            Results.Json(await chat.ListAsync(user(http), http.RequestAborted).ConfigureAwait(false), json.ListChatConversationDto));
        api.MapPost("/conversations", async (HttpContext http, ChatService chat) =>
            await ReadAsync(http, json.NewConversationRequest).ConfigureAwait(false) is { } request
                ? Results.Json(await chat.CreateAsync(user(http), request, http.RequestAborted).ConfigureAwait(false), json.ChatConversationDetailDto)
                : Results.BadRequest());
        api.MapGet("/conversations/{id:guid}", async (HttpContext http, Guid id, ChatService chat) =>
            Results.Json(await chat.GetAsync(user(http), id, http.RequestAborted).ConfigureAwait(false), json.ChatConversationDetailDto));
        api.MapPatch("/conversations/{id:guid}", async (HttpContext http, Guid id, ChatService chat) =>
            await ReadAsync(http, json.RenameConversationRequest).ConfigureAwait(false) is { } request
                ? Results.Json(await chat.RenameAsync(user(http), id, request.Name, http.RequestAborted).ConfigureAwait(false), json.ChatConversationDetailDto)
                : Results.BadRequest());
        api.MapDelete("/conversations/{id:guid}", async (HttpContext http, Guid id, ChatService chat) =>
        {
            await chat.DeleteAsync(user(http), id, http.RequestAborted).ConfigureAwait(false);
            return Results.NoContent();
        });

        api.MapPost("/conversations/{id:guid}/members", async (HttpContext http, Guid id, ChatService chat) =>
            await ReadAsync(http, json.AddChatMemberRequest).ConfigureAwait(false) is { } request
                ? Results.Json(await chat.AddMemberAsync(user(http), id, request, http.RequestAborted).ConfigureAwait(false), json.ChatConversationDetailDto)
                : Results.BadRequest());
        api.MapPatch("/conversations/{id:guid}/members/{memberId:guid}", async (HttpContext http, Guid id, Guid memberId, ChatService chat) =>
            await ReadAsync(http, json.ChatAdminRequest).ConfigureAwait(false) is { } request
                ? Results.Json(await chat.SetAdminAsync(user(http), id, memberId, request.IsAdmin, http.RequestAborted).ConfigureAwait(false), json.ChatConversationDetailDto)
                : Results.BadRequest());
        api.MapDelete("/conversations/{id:guid}/members/{memberId:guid}", async (HttpContext http, Guid id, Guid memberId, ChatService chat) =>
        {
            await chat.RemoveMemberAsync(user(http), id, memberId, http.RequestAborted).ConfigureAwait(false);
            return Results.NoContent();
        });
        api.MapPost("/conversations/{id:guid}/keys", async (HttpContext http, Guid id, ChatService chat) =>
            await ReadAsync(http, json.ChatKeysRequest).ConfigureAwait(false) is { } request
                ? Results.Json(await chat.PutKeysAsync(user(http), id, request, http.RequestAborted).ConfigureAwait(false), json.ChatConversationDetailDto)
                : Results.BadRequest());

        api.MapGet("/conversations/{id:guid}/messages", async (HttpContext http, Guid id, ChatService chat, [FromQuery] long? after, [FromQuery] long? before) =>
            Results.Json(await chat.MessagesAsync(user(http), id, after, before, http.RequestAborted).ConfigureAwait(false), json.ChatMessagesDto));
        api.MapPost("/conversations/{id:guid}/messages", async (HttpContext http, Guid id, ChatService chat) =>
            await ReadAsync(http, json.NewChatMessageRequest).ConfigureAwait(false) is { } request
                ? Results.Json(await chat.SendAsync(user(http), id, request, http.RequestAborted).ConfigureAwait(false), json.ChatMessageDto)
                : Results.BadRequest());
        api.MapPost("/conversations/{id:guid}/read", async (HttpContext http, Guid id, ChatService chat) =>
        {
            if (await ReadAsync(http, json.ChatReadRequest).ConfigureAwait(false) is not { } request)
            {
                return Results.BadRequest();
            }

            await chat.MarkReadAsync(user(http), id, request.Seq, http.RequestAborted).ConfigureAwait(false);
            return Results.NoContent();
        });
        api.MapDelete("/messages/{id:guid}", async (HttpContext http, Guid id, ChatService chat) =>
        {
            await chat.DeleteMessageAsync(user(http), id, http.RequestAborted).ConfigureAwait(false);
            return Results.NoContent();
        });

        api.MapPost("/conversations/{id:guid}/files", async (HttpContext http, Guid id, ChatService chat) =>
            Results.Json(await chat.AddFileAsync(user(http), id, http.Request.Body, http.RequestAborted).ConfigureAwait(false), json.ChatFileDto));
        api.MapGet("/files/{id:guid}", async (HttpContext http, Guid id, ChatService chat) =>
            await chat.OpenFileAsync(user(http), id, http.RequestAborted).ConfigureAwait(false) is { } content
                ? Results.Stream(content, "application/octet-stream")
                : Results.NotFound());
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

    // For the browser: checks the antiforgery token on every change, and answers a refusal with its reason in the
    // person's language, in the same form the member API uses.
    private static async ValueTask<object?> CheckWebAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        // Reading needs no token (a photo is shown by a plain picture element); every change does.
        if (!await http.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(http).ConfigureAwait(false))
        {
            return Results.StatusCode(StatusCodes.Status400BadRequest);
        }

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
            return Results.Json(new MemberErrorDto(PortalText.Message(ex)), ChatJsonContext.Default.MemberErrorDto, statusCode: status);
        }
    }
}
