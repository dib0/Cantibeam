using Cantibeam.Portal.Infrastructure;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Library;
using Cantibeam.Portal.Services.Planning;
using Cantibeam.Sync.Contracts;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.Features;

namespace Cantibeam.Portal.Api;

/// <summary>
/// File uploads from the pages, as plain HTTP requests instead of over the page's live (SignalR) connection: the
/// browser streams the file as the request body, so large videos neither block the page nor need the connection
/// to stay up, and the page can show progress. The services stream the body into the encrypted store as it arrives.
/// The person must be signed in, and the request must carry the page's antiforgery token in the
/// <see cref="TokenHeader"/> header, so another site cannot make a browser upload files.
/// </summary>
public static class Uploads
{
    /// <summary>The header with the antiforgery token (ASP.NET Core's default header name).</summary>
    public const string TokenHeader = "RequestVerificationToken";

    /// <summary>The address a page uploads a media file of a schedule to; the file name follows in <c>name</c>.</summary>
    public static string ScheduleUrl(Guid scheduleId) => $"/upload/schedule/{scheduleId}";

    /// <summary>The address a page uploads a Bible or media file of the library to.</summary>
    public static string LibraryUrl(LibraryFileKind kind) => $"/upload/library/{(kind == LibraryFileKind.Bible ? "bible" : "media")}";

    /// <summary>The address a page uploads the new file of a standard presentation to (its library name in <c>replace</c>).</summary>
    public static string ReplacePresentationUrl(string name) => LibraryUrl(LibraryFileKind.Media) + "?replace=" + Uri.EscapeDataString(name ?? string.Empty);

    public static void MapUploads(this IEndpointRouteBuilder routes)
    {
        // The token is checked below, from the header; the built-in check only reads form posts.
        var group = routes.MapGroup("/upload").RequireAuthorization().WithoutStatusPages().DisableAntiforgery().AddEndpointFilter(CheckAsync);

        // Answers the item to add to the schedule: the stored file's address and its name.
        group.MapPost("/schedule/{id:guid}", async (HttpContext http, Guid id, string? name, ScheduleService schedules) =>
        {
            var item = await schedules.AddFileAsync(CurrentUser.IdOf(http.User)!.Value, id, http.Request.Body, name ?? string.Empty, http.Request.ContentType, http.RequestAborted).ConfigureAwait(false);
            var (path, fileName) = ScheduleService.FileOf(item);
            return Results.Ok(new UploadedItem(path, fileName));
        });

        // With "replace" the file takes the place of that standard presentation, whatever the new file is called.
        group.MapPost("/library/{kind}", async (HttpContext http, string kind, string? name, string? replace, LibraryService library) =>
            SyncApiEndpoints.ParseKind(kind) switch
            {
                LibraryFileKind.Media when !string.IsNullOrEmpty(replace) =>
                    Results.Ok(await library.ReplacePresentationAsync(CurrentUser.IdOf(http.User)!.Value, replace, name ?? string.Empty, http.Request.Body, http.RequestAborted).ConfigureAwait(false)),
                { } k => Results.Ok(await library.UploadAsync(CurrentUser.IdOf(http.User)!.Value, k, name ?? string.Empty, http.Request.Body, http.RequestAborted).ConfigureAwait(false)),
                _ => Results.NotFound(),
            });
    }

    // Checks the token and the size before the body is read, and turns the services' refusals into an answer with
    // a translated message the page shows as it is.
    private static async ValueTask<object?> CheckAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        try
        {
            await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http).ConfigureAwait(false);
        }
        catch (AntiforgeryValidationException)
        {
            return Results.StatusCode(StatusCodes.Status400BadRequest);
        }

        var limit = http.Features.Get<IHttpMaxRequestBodySizeFeature>()?.MaxRequestBodySize;
        if (http.Request.ContentLength is { } length && limit is { } max && length > max)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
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
            return Results.Json(new UploadError(PortalText.Message(ex)), statusCode: status);
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            // A body without a length that turned out too large while streaming.
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }
    }
}

/// <summary>The answer to a schedule upload: what the editor adds to its items.</summary>
public sealed record UploadedItem(string Path, string Name);

/// <summary>The answer to a refused upload: a message in the person's language.</summary>
public sealed record UploadError(string Error);
