using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Sync;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.Options;

namespace Cantibeam.Portal.Mcp;

/// <summary>
/// Guards the MCP endpoint: only an AI assistant's access token is accepted (OAuth 2.0, see
/// <see cref="Api.OAuthMetadata"/>). Without one the answer is 401 with the address of the protected resource
/// metadata (RFC 9728), from which an MCP client finds how to sign in.
/// </summary>
public sealed class McpAuthentication(RequestDelegate next)
{
    /// <summary>Where the checked <see cref="AppPrincipal"/> is kept for the tools.</summary>
    public const string PrincipalKey = "Cantibeam.Assistant";

    /// <summary>The path of the MCP endpoint.</summary>
    public const string Path = "/mcp";

    public async Task InvokeAsync(HttpContext context, AppLinkService links, IOptions<PortalOptions> options)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(links);
        ArgumentNullException.ThrowIfNull(options);
        if (context.Features.Get<IStatusCodePagesFeature>() is { } statusPages)
        {
            statusPages.Enabled = false;
        }

        var header = context.Request.Headers.Authorization.ToString();
        var token = header.StartsWith("Bearer ", StringComparison.Ordinal) ? header["Bearer ".Length..].Trim() : null;
        var app = await links.AuthenticateAsync(token, context.RequestAborted).ConfigureAwait(false);
        var metadata = Api.OAuthMetadata.ResourceMetadataUrl(options.Value.PublicBase(BaseOf(context.Request)));
        if (app is null)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.Headers.WWWAuthenticate = token is null
                ? $"Bearer resource_metadata=\"{metadata}\""
                : $"Bearer error=\"invalid_token\", resource_metadata=\"{metadata}\"";
            return;
        }

        // A Cantibeam app's token syncs the library; it is not for the MCP server.
        if (app.Kind != AppLinkKind.Assistant)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            context.Response.Headers.WWWAuthenticate = $"Bearer error=\"insufficient_scope\", resource_metadata=\"{metadata}\"";
            return;
        }

        context.Items[PrincipalKey] = app;
        await next(context).ConfigureAwait(false);
    }

    /// <summary>The address the request came to, up to the application's base path.</summary>
    internal static Uri BaseOf(HttpRequest request) => new($"{request.Scheme}://{request.Host}{request.PathBase}/");
}
