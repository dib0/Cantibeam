using System.Globalization;
using Cantibeam.Portal.Infrastructure;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Library;
using Cantibeam.Portal.Services.Planning;
using Microsoft.AspNetCore.Mvc;

namespace Cantibeam.Portal.Api;

/// <summary>Downloads for signed-in members: schedule packages, schedule media, library files and the usage report.</summary>
public static class Downloads
{
    public static void MapDownloads(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/download").RequireAuthorization().WithoutStatusPages().AddEndpointFilter(MapErrorsAsync);

        group.MapGet("/schedule/{id:guid}", async (HttpContext http, Guid id, ScheduleService schedules) =>
        {
            var userId = CurrentUser.IdOf(http.User)!.Value;
            var temp = Path.GetTempFileName();
            try
            {
                string name;
                await using (var output = File.Create(temp))
                {
                    name = await schedules.WritePackageAsync(userId, id, output, http.RequestAborted).ConfigureAwait(false);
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

        // The schedule as a booklet for musicians: the order of service, then every song on a page of its own.
        group.MapGet("/schedule/{id:guid}/booklet.{format}", async (HttpContext http, Guid id, string format, SharingService sharing, [FromQuery] bool chords = false) =>
            Booklets.IsFormat(format)
                ? Booklets.File(await sharing.GetForMemberAsync(CurrentUser.IdOf(http.User)!.Value, id, http.RequestAborted).ConfigureAwait(false), format, chords)
                : Results.NotFound());

        group.MapGet("/schedule/{scheduleId:guid}/file/{fileId:guid}", async (HttpContext http, Guid scheduleId, Guid fileId, ScheduleService schedules) =>
            await schedules.OpenFileAsync(CurrentUser.IdOf(http.User)!.Value, scheduleId, fileId, http.RequestAborted).ConfigureAwait(false) is { } file
                ? Results.File(file.Content, file.ContentType, file.FileName)
                : Results.NotFound());

        group.MapGet("/library/{kind}/{**name}", async (HttpContext http, string kind, string name, LibraryService library) =>
            SyncApiEndpoints.ParseKind(kind) is { } k
            && await library.OpenAsync(CurrentUser.IdOf(http.User)!.Value, k, name, http.RequestAborted).ConfigureAwait(false) is { } file
                ? Results.File(file.Content, "application/octet-stream", name.Split('/')[^1])
                : Results.NotFound());

        group.MapGet("/usage", async (HttpContext http, LibraryService library, [FromQuery] string? from, [FromQuery] string? to) =>
        {
            if (!DateOnly.TryParseExact(from, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
                || !DateOnly.TryParseExact(to, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end) || end < start)
            {
                return Results.BadRequest();
            }

            var csv = await library.UsageCsvAsync(CurrentUser.IdOf(http.User)!.Value,
                new DateTimeOffset(start.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero),
                new DateTimeOffset(end.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero), http.RequestAborted).ConfigureAwait(false);
            return Results.File(csv, "text/csv; charset=utf-8", $"song-usage-{start:yyyy-MM-dd}-{end:yyyy-MM-dd}.csv");
        });
    }

    private static async ValueTask<object?> MapErrorsAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context).ConfigureAwait(false);
        }
        catch (PortalException ex)
        {
            return ex.Kind == PortalErrorKind.Forbidden ? Results.StatusCode(StatusCodes.Status403Forbidden) : Results.NotFound();
        }
    }
}
