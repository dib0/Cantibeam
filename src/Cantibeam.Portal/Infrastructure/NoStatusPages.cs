using Microsoft.AspNetCore.Diagnostics;

namespace Cantibeam.Portal.Infrastructure;

/// <summary>
/// Keeps an endpoint's bare status codes: without this a 404 from the API would be replaced by the HTML
/// not-found page (and re-run with the API's method, which the page does not accept).
/// </summary>
public static class NoStatusPages
{
    public static TBuilder WithoutStatusPages<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(static (context, next) =>
        {
            if (context.HttpContext.Features.Get<IStatusCodePagesFeature>() is { } feature)
            {
                feature.Enabled = false;
            }

            return next(context);
        });
}
