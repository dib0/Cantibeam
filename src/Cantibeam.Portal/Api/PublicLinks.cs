using System.Globalization;
using Cantibeam.Portal.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Planning;
using Microsoft.Extensions.Options;

namespace Cantibeam.Portal.Api;

/// <summary>Links that work without signing in: the calendar feed. (A shared schedule is the page /share.)</summary>
public static class PublicLinks
{
    public static void MapPublicLinks(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/calendar/{organisationId:guid}/{token}.ics", async (HttpContext http, Guid organisationId, string token, SharingService sharing, IOptions<PortalOptions> options) =>
        {
            var portalBase = options.Value.PublicBase(new Uri($"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}/"));
            var calendar = await sharing.CalendarAsync(organisationId, token, portalBase, http.RequestAborted).ConfigureAwait(false);
            if (calendar is null)
            {
                return Results.NotFound();
            }

            http.Response.Headers.CacheControl = "private, max-age=900";
            return Results.Text(calendar, "text/calendar; charset=utf-8");
        }).AllowAnonymous().WithoutStatusPages().RequireRateLimiting(RateLimits.Api);

        // The shared schedule as a file to print or pass on, for whoever has the share link.
        routes.MapGet("/share/{id:guid}/{token}/booklet.{format}", async (HttpContext http, Guid id, string token, string format, SharingService sharing, [FromQuery] bool chords = false) =>
        {
            if (!Booklets.IsFormat(format) || await sharing.GetSharedAsync(id, token, http.RequestAborted).ConfigureAwait(false) is not { } shared)
            {
                return Results.NotFound();
            }

            // The organisation's language, as on the shared page.
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = new CultureInfo(shared.Language);
            http.Response.Headers.CacheControl = "private, no-store";
            return Booklets.File(shared, format, chords);
        }).AllowAnonymous().WithoutStatusPages().RequireRateLimiting(RateLimits.Api);
    }
}
