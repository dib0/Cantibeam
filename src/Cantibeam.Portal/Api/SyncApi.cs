using Cantibeam.Portal.Data.Entities;
using System.Globalization;
using Cantibeam.Portal.Infrastructure;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Sync;
using Cantibeam.Sync.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace Cantibeam.Portal.Api;

/// <summary>
/// The sync API for linked Cantibeam apps (<c>/api/v1</c>). Every call needs the app's access token as a bearer
/// token; the organisation comes from the token, never from the request.
/// </summary>
public static class SyncApiEndpoints
{
    private const string AppKey = "Cantibeam.App";

    public static void MapSyncApi(this IEndpointRouteBuilder routes)
    {
        var api = routes.MapGroup("/api/" + SyncApi.ApiVersion)
            .WithoutStatusPages()
            .AddEndpointFilter(AuthenticateAppAsync)
            .RequireRateLimiting(RateLimits.Api)
            .DisableAntiforgery();

        api.MapGet("/link", async (HttpContext http, AppLinkService links) =>
            Results.Json(await links.GetLinkInfoAsync(App(http), http.RequestAborted).ConfigureAwait(false), SyncJsonContext.Default.LinkInfoDto));
        api.MapDelete("/link", async (HttpContext http, AppLinkService links) =>
        {
            await links.UnlinkSelfAsync(App(http), http.RequestAborted).ConfigureAwait(false);
            return Results.NoContent();
        });

        api.MapPost("/sync/songs", async (HttpContext http, SyncService sync) =>
        {
            var request = await http.Request.ReadFromJsonAsync(SyncJsonContext.Default.SongSyncRequest, http.RequestAborted).ConfigureAwait(false);
            return request is null
                ? Results.BadRequest()
                : Results.Json(await sync.SyncSongsAsync(App(http), request, http.RequestAborted).ConfigureAwait(false), SyncJsonContext.Default.SongSyncResponse);
        });
        api.MapPost("/sync/usage", async (HttpContext http, SyncService sync) =>
        {
            var request = await http.Request.ReadFromJsonAsync(SyncJsonContext.Default.UsageSyncRequest, http.RequestAborted).ConfigureAwait(false);
            return request is null
                ? Results.BadRequest()
                : Results.Json(await sync.SyncUsageAsync(App(http), request, http.RequestAborted).ConfigureAwait(false), SyncJsonContext.Default.UsageSyncResponse);
        });

        api.MapGet("/library/{kind}", async (HttpContext http, string kind, SyncService sync) =>
            ParseKind(kind) is { } k
                ? Results.Json((await sync.ListFilesAsync(App(http).OrganisationId, k, http.RequestAborted).ConfigureAwait(false)).ToList(), SyncJsonContext.Default.ListLibraryFileDto)
                : Results.NotFound());
        api.MapGet("/library/{kind}/{**name}", async (HttpContext http, string kind, string name, SyncService sync) =>
        {
            if (ParseKind(kind) is not { } k || await sync.OpenFileAsync(App(http).OrganisationId, k, name, http.RequestAborted).ConfigureAwait(false) is not { } file)
            {
                return Results.NotFound();
            }

            http.Response.Headers["X-Content-Sha256"] = file.File.Sha256;
            return Results.Stream(file.Content, "application/octet-stream", lastModified: file.File.Modified);
        });
        api.MapPut("/library/{kind}/{**name}", async (HttpContext http, string kind, string name, SyncService sync) =>
        {
            if (ParseKind(kind) is not { } k)
            {
                return Results.NotFound();
            }

            DateTimeOffset? modified = DateTimeOffset.TryParse(http.Request.Headers["X-Modified"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var m) ? m : null;
            var entry = await sync.PutFileAsync(App(http).OrganisationId, k, name, http.Request.Body, modified, http.RequestAborted).ConfigureAwait(false);
            return Results.Json(new List<LibraryFileDto> { entry }, SyncJsonContext.Default.ListLibraryFileDto);
        });
        api.MapDelete("/library/{kind}/{**name}", async (HttpContext http, string kind, string name, SyncService sync) =>
            ParseKind(kind) is { } k && await sync.DeleteFileAsync(App(http).OrganisationId, k, name, http.RequestAborted).ConfigureAwait(false)
                ? Results.NoContent()
                : Results.NotFound());

        api.MapGet("/schedules", async (HttpContext http, SyncService sync, [FromQuery] string? from, [FromQuery] string? to, [FromQuery] bool? drafts) =>
        {
            if (!TryDate(from, out var start) || !TryDate(to, out var end))
            {
                return Results.BadRequest();
            }

            var list = await sync.ListSchedulesAsync(App(http), start, end, drafts == true, http.RequestAborted).ConfigureAwait(false);
            return Results.Json(list.ToList(), SyncJsonContext.Default.ListScheduleSummaryDto);
        });
        api.MapGet("/schedules/{id:guid}/package", async (HttpContext http, Guid id, SyncService sync) =>
        {
            // Written to a temporary file first, so a failure becomes a clean error instead of a cut-off download.
            var temp = Path.GetTempFileName();
            try
            {
                string name;
                await using (var output = File.Create(temp))
                {
                    name = await sync.WriteSchedulePackageAsync(App(http), id, output, http.RequestAborted).ConfigureAwait(false);
                }

                var stream = new FileStream(temp, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
                return Results.File(stream, "application/zip", name);
            }
            catch
            {
                File.Delete(temp);
                throw;
            }
        });
        api.MapPost("/schedules", async (HttpContext http, SyncService sync, [FromQuery] string? date, [FromQuery] string? title) =>
        {
            if (!TryDate(date, out var day) || string.IsNullOrWhiteSpace(title))
            {
                return Results.BadRequest();
            }

            var id = await sync.UploadScheduleAsync(App(http), http.Request.Body, day, title, http.RequestAborted).ConfigureAwait(false);
            return Results.Created($"/schedules/{id}", new ScheduleSummaryDto(id, day, title, ScheduleStatus.Draft, DateTimeOffset.UtcNow, 0, 0));
        });
        api.MapPut("/schedules/{id:guid}/package", async (HttpContext http, Guid id, SyncService sync, [FromQuery] int? version, [FromQuery] bool? reopen) =>
        {
            if (version is not { } expected)
            {
                return Results.BadRequest();
            }

            try
            {
                var saved = await sync.ReplaceScheduleAsync(App(http), id, expected, http.Request.Body, reopen == true, http.RequestAborted).ConfigureAwait(false);
                return Results.Json(saved, SyncJsonContext.Default.ScheduleSummaryDto);
            }
            catch (PortalException ex) when (ex.Message == Cantibeam.Portal.Services.Planning.ScheduleService.ReadyOnPortal)
            {
                // Its own status: an app that knows it asks its user and sends again with reopen; an older app shows the text.
                return Results.Text(ex.Message, "text/plain", System.Text.Encoding.UTF8, StatusCodes.Status423Locked);
            }
        });
    }

    internal static LibraryFileKind? ParseKind(string kind) => kind switch
    {
        "bible" => LibraryFileKind.Bible,
        "media" => LibraryFileKind.Media,
        _ => null,
    };

    private static bool TryDate(string? text, out DateOnly date) => DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private static AppPrincipal App(HttpContext http) => (AppPrincipal)http.Items[AppKey]!;

    // Checks the bearer token and turns refused actions into the right status codes.
    private static async ValueTask<object?> AuthenticateAppAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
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

        // An AI assistant's token is for the MCP server only: it may never sync or download the library.
        if (app.Kind != AppLinkKind.Desktop)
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
            return ex.Kind switch
            {
                PortalErrorKind.NotFound => Results.NotFound(),
                PortalErrorKind.Forbidden => Results.StatusCode(StatusCodes.Status403Forbidden),
                PortalErrorKind.Conflict => Results.Conflict(ex.Message),
                PortalErrorKind.Unavailable => Results.StatusCode(StatusCodes.Status503ServiceUnavailable),
                _ => Results.BadRequest(PortalText.T("en", ex.Message)),
            };
        }
    }
}
