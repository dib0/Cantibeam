using Cantibeam.Portal.Infrastructure;
using Cantibeam.Portal.Services.Sync;
using Cantibeam.Sync.Contracts;

namespace Cantibeam.Portal.Api;

/// <summary>The OAuth token endpoint (RFC 6749 section 3.2). The authorisation (consent) page is a Blazor page.</summary>
public static class OAuthEndpoints
{
    public static void MapOAuthEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/oauth/token", async (HttpContext http, AppLinkService links) =>
        {
            // Answers must never be cached (RFC 6749 section 5.1).
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers.Pragma = "no-cache";
            if (!http.Request.HasFormContentType)
            {
                return Error("invalid_request", "Send the request as a form.");
            }

            var form = await http.Request.ReadFormAsync(http.RequestAborted).ConfigureAwait(false);
            try
            {
                var tokens = form["grant_type"].ToString() switch
                {
                    "authorization_code" => await links.ExchangeCodeAsync(form["code"], form["code_verifier"], form["redirect_uri"], form["client_id"], http.RequestAborted).ConfigureAwait(false),
                    "refresh_token" => await links.RefreshAsync(form["refresh_token"], form["client_id"], http.RequestAborted).ConfigureAwait(false),
                    _ => throw new OAuthException("unsupported_grant_type", "Use authorization_code or refresh_token."),
                };
                return Results.Json(tokens, SyncJsonContext.Default.TokenResponseDto);
            }
            catch (OAuthException ex)
            {
                return Error(ex.Error, ex.Message);
            }
        }).DisableAntiforgery().WithoutStatusPages().RequireRateLimiting(RateLimits.Sensitive);
    }

    private static IResult Error(string error, string description) =>
        Results.Json(new TokenErrorDto(error, description), SyncJsonContext.Default.TokenErrorDto, statusCode: error == "invalid_client" ? 401 : 400);
}
