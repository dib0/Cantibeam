using System.Text.Json;
using System.Text.Json.Nodes;
using Cantibeam.Portal.Infrastructure;
using Cantibeam.Portal.Mcp;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Sync;
using Microsoft.Extensions.Options;

namespace Cantibeam.Portal.Api;

/// <summary>
/// What an MCP client needs to sign in by itself (MCP authorization): the protected resource metadata
/// (RFC 9728), the authorization server metadata (RFC 8414) and dynamic client registration (RFC 7591). The
/// authorisation page and the token endpoint are the ones the Cantibeam app uses.
/// </summary>
public static class OAuthMetadata
{
    /// <summary>The path of the protected resource metadata.</summary>
    public const string ResourcePath = "/.well-known/oauth-protected-resource";

    /// <summary>The address of the protected resource metadata, for the WWW-Authenticate header.</summary>
    public static string ResourceMetadataUrl(Uri publicBase) => new Uri(publicBase, ResourcePath.TrimStart('/')).AbsoluteUri;

    /// <summary>The MCP endpoint's address: the resource its tokens are for.</summary>
    public static string McpUrl(Uri publicBase) => new Uri(publicBase, McpAuthentication.Path.TrimStart('/')).AbsoluteUri;

    public static void MapOAuthMetadata(this IEndpointRouteBuilder routes)
    {
        // The plain path and the one with the resource's path appended (RFC 9728 section 3.1) answer the same.
        foreach (var path in new[] { ResourcePath, ResourcePath + McpAuthentication.Path })
        {
            routes.MapGet(path, (HttpContext http, IOptions<PortalOptions> options) =>
            {
                var issuer = Issuer(http, options.Value);
                return Json(new JsonObject
                {
                    ["resource"] = McpUrl(new Uri(issuer + "/")),
                    ["authorization_servers"] = new JsonArray(issuer),
                    ["bearer_methods_supported"] = new JsonArray("header"),
                    ["resource_name"] = "Cantibeam Portal",
                });
            }).WithoutStatusPages();
        }

        routes.MapGet("/.well-known/oauth-authorization-server", (HttpContext http, IOptions<PortalOptions> options) =>
        {
            var issuer = Issuer(http, options.Value);
            return Json(new JsonObject
            {
                ["issuer"] = issuer,
                ["authorization_endpoint"] = issuer + "/oauth/authorize",
                ["token_endpoint"] = issuer + "/oauth/token",
                ["registration_endpoint"] = issuer + "/oauth/register",
                ["response_types_supported"] = new JsonArray("code"),
                ["grant_types_supported"] = new JsonArray("authorization_code", "refresh_token"),
                ["code_challenge_methods_supported"] = new JsonArray("S256"),
                ["token_endpoint_auth_methods_supported"] = new JsonArray("none"),
            });
        }).WithoutStatusPages();

        routes.MapPost("/oauth/register", async (HttpContext http, AppLinkService links) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            JsonObject? request;
            try
            {
                request = JsonNode.Parse(await ReadLimitedAsync(http.Request.Body, MaxRegistrationBytes, http.RequestAborted).ConfigureAwait(false)) as JsonObject;
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException)
            {
                request = null;
            }

            if (request is null)
            {
                return Error("invalid_client_metadata", "Send the client metadata as a JSON object.");
            }

            try
            {
                // Only public clients with the code flow: a client that wants a secret or other grants is refused.
                var method = Text(request, "token_endpoint_auth_method") ?? "none";
                if (method != "none")
                {
                    throw new OAuthException("invalid_client_metadata", "Only public clients are supported: use token_endpoint_auth_method none with PKCE.");
                }

                var uris = request["redirect_uris"] is JsonArray array
                    ? array.Select(u => u is JsonValue v && v.TryGetValue<string>(out var s) ? s : string.Empty).ToList()
                    : [];
                var client = await links.RegisterClientAsync(Text(request, "client_name"), uris, http.RequestAborted).ConfigureAwait(false);
                return Json(new JsonObject
                {
                    ["client_id"] = client.ClientId,
                    ["client_id_issued_at"] = client.IssuedAt.ToUnixTimeSeconds(),
                    ["client_name"] = client.ClientName,
                    ["redirect_uris"] = new JsonArray([.. client.RedirectUris.Select(u => (JsonNode)u)]),
                    ["token_endpoint_auth_method"] = "none",
                    ["grant_types"] = new JsonArray("authorization_code", "refresh_token"),
                    ["response_types"] = new JsonArray("code"),
                }, StatusCodes.Status201Created);
            }
            catch (OAuthException ex)
            {
                return Error(ex.Error, ex.Message);
            }
        }).DisableAntiforgery().WithoutStatusPages().RequireRateLimiting(RateLimits.Sensitive);
    }

    /// <summary>The largest registration request read; real ones are a few hundred bytes.</summary>
    private const int MaxRegistrationBytes = 16 * 1024;

    // Reads a request body, refusing one longer than the limit instead of holding it all in memory.
    private static async Task<byte[]> ReadLimitedAsync(Stream body, int limit, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        int read;
        while ((read = await body.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > limit)
            {
                throw new InvalidDataException("The request is too large.");
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    // The portal's own address without a trailing slash: the configured public address, or the request's.
    private static string Issuer(HttpContext http, PortalOptions options) =>
        options.PublicBase(McpAuthentication.BaseOf(http.Request)).AbsoluteUri.TrimEnd('/');

    private static string? Text(JsonObject json, string name) =>
        json[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static IResult Json(JsonObject body, int status = StatusCodes.Status200OK) =>
        Results.Text(body.ToJsonString(), "application/json", statusCode: status);

    private static IResult Error(string error, string description) =>
        Json(new JsonObject { ["error"] = error, ["error_description"] = description }, StatusCodes.Status400BadRequest);
}
