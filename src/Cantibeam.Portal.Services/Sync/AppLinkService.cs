using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Security;
using Cantibeam.Sync.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Cantibeam.Portal.Services.Sync;

/// <summary>A linked app as listed for owners (all) or members (their own).</summary>
public sealed record AppLinkView(Guid Id, string DeviceName, string UserName, Guid UserId, DateTimeOffset CreatedAt, DateTimeOffset? LastSeenAt);

/// <summary>The app link an API call is made for, after its access token was checked.</summary>
public sealed record AppPrincipal(Guid LinkId, Guid OrganisationId, Guid UserId);

/// <summary>Why an OAuth request was refused, in RFC 6749 terms.</summary>
public sealed class OAuthException(string error, string description) : Exception(description)
{
    /// <summary>The OAuth error code ("invalid_grant", "invalid_request"...).</summary>
    public string Error { get; } = error;
}

/// <summary>
/// Linking Cantibeam apps with OAuth 2.0 for native apps: authorisation code with PKCE (S256) and a loopback
/// redirect (RFC 8252 section 7.3). Codes and tokens are random, stored only as hashes, and bound to the link,
/// so deleting a link revokes everything at once.
/// </summary>
public sealed class AppLinkService(PortalDb portal, AuditLog audit, ILogger<AppLinkService> logger)
{
    /// <summary>
    /// True for a redirect address the desktop app may use: http on the loopback address with any port
    /// (RFC 8252 section 7.3). Anything else is refused, so a code can never be sent to another site.
    /// </summary>
    public static bool IsAllowedRedirect(string? redirectUri) =>
        Uri.TryCreate(redirectUri, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttp
        && (uri.Host == "127.0.0.1" || uri.Host == "[::1]")
        && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment) && string.IsNullOrEmpty(uri.UserInfo);

    /// <summary>
    /// Checks an authorisation request before the consent page is shown. Throws <see cref="OAuthException"/> for
    /// a request that must not be answered with a redirect (bad client or redirect address).
    /// </summary>
    public static void ValidateRequest(string? clientId, string? redirectUri, string? responseType, string? codeChallenge, string? codeChallengeMethod)
    {
        if (clientId != SyncApi.DesktopClientId)
        {
            throw new OAuthException("unauthorized_client", "Unknown client.");
        }

        if (!IsAllowedRedirect(redirectUri))
        {
            throw new OAuthException("invalid_request", "The redirect address must be on this computer (http://127.0.0.1).");
        }

        if (responseType != "code")
        {
            throw new OAuthException("unsupported_response_type", "Only the authorisation code flow is supported.");
        }

        if (codeChallengeMethod != "S256" || codeChallenge is not { Length: 43 } || !codeChallenge.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            throw new OAuthException("invalid_request", "PKCE with S256 is required.");
        }
    }

    /// <summary>
    /// After the user agreed on the consent page: a one-time code for the app. Only owners and members allowed by
    /// an owner may link apps.
    /// </summary>
    public async Task<string> CreateCodeAsync(Guid userId, string deviceName, string redirectUri, string codeChallenge, CancellationToken cancellationToken = default)
    {
        if (!IsAllowedRedirect(redirectUri))
        {
            throw new OAuthException("invalid_request", "The redirect address must be on this computer (http://127.0.0.1).");
        }

        var name = Organisations.OrganisationService.RequireText(deviceName, 100, "Enter a name for this computer.");
        var (db, user) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            if (!user.MayLinkApps)
            {
                throw new PortalException(PortalErrorKind.Forbidden, "Only owners, and members an owner allowed, can link a Cantibeam app.");
            }

            var code = Secrets.NewToken();
            db.AuthorisationCodes.Add(new AuthorisationCode
            {
                CodeHash = Secrets.Hash(code),
                OrganisationId = user.OrganisationId,
                UserId = userId,
                DeviceName = name,
                CodeChallenge = codeChallenge,
                RedirectUri = redirectUri,
                ExpiresAt = portal.Now + AuthorisationCode.Lifetime,
            });
            // Old codes are of no use to anyone.
            var now = portal.Now;
            await db.AuthorisationCodes.Where(c => c.ExpiresAt < now).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return code;
        }
    }

    /// <summary>
    /// The token endpoint's authorisation_code grant: checks the code, the PKCE verifier and the redirect address,
    /// creates the app link and returns its first tokens.
    /// </summary>
    public async Task<TokenResponseDto> ExchangeCodeAsync(string? code, string? codeVerifier, string? redirectUri, string? clientId, CancellationToken cancellationToken = default)
    {
        if (clientId != SyncApi.DesktopClientId)
        {
            throw new OAuthException("invalid_client", "Unknown client.");
        }

        if (string.IsNullOrEmpty(code) || code.Length > 100 || !Secrets.IsValidPkceVerifier(codeVerifier))
        {
            throw new OAuthException("invalid_request", "The code and code verifier are required.");
        }

        await using var db = portal.Unscoped();
        var hash = Secrets.Hash(code);
        var stored = await db.AuthorisationCodes.SingleOrDefaultAsync(c => c.CodeHash == hash, cancellationToken).ConfigureAwait(false);
        if (stored is null || stored.Used || stored.ExpiresAt <= portal.Now)
        {
            throw new OAuthException("invalid_grant", "The code is not valid (any more).");
        }

        // A code is used once, also when the rest of the request is wrong. The update only succeeds while the code
        // is unused, so two requests racing with the same code cannot both get tokens.
        var claimed = await db.AuthorisationCodes.Where(c => c.Id == stored.Id && !c.Used)
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.Used, true), cancellationToken).ConfigureAwait(false);
        if (claimed == 0)
        {
            throw new OAuthException("invalid_grant", "The code is not valid (any more).");
        }
        if (stored.RedirectUri != redirectUri || !Secrets.FixedTimeEquals(Secrets.PkceChallenge(codeVerifier!), stored.CodeChallenge))
        {
            throw new OAuthException("invalid_grant", "The code does not belong to this request.");
        }

        var user = await db.Users.Include(u => u.Organisation).SingleOrDefaultAsync(u => u.Id == stored.UserId, cancellationToken).ConfigureAwait(false);
        if (user is not { MayLinkApps: true, Organisation.DeletionRequestedAt: null } || user.OrganisationId != stored.OrganisationId)
        {
            throw new OAuthException("invalid_grant", "This account may not link apps.");
        }

        var link = new AppLink { OrganisationId = user.OrganisationId, UserId = user.Id, DeviceName = stored.DeviceName, CreatedAt = portal.Now, LastSeenAt = portal.Now };
        db.AppLinks.Add(link);
        var response = IssueTokens(db, link);
        audit.Add(db, user.OrganisationId, user, AuditAction.AppLinked, link.DeviceName);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        logger.LogInformation("App {Link} linked to organisation {Organisation}", link.Id, link.OrganisationId);
        return response;
    }

    /// <summary>
    /// The token endpoint's refresh_token grant: replaces the refresh token and returns a new access token. A
    /// refresh token used twice means it leaked, so the whole link is revoked.
    /// </summary>
    public async Task<TokenResponseDto> RefreshAsync(string? refreshToken, string? clientId, CancellationToken cancellationToken = default)
    {
        if (clientId != SyncApi.DesktopClientId)
        {
            throw new OAuthException("invalid_client", "Unknown client.");
        }

        if (string.IsNullOrEmpty(refreshToken) || refreshToken.Length > 100)
        {
            throw new OAuthException("invalid_request", "The refresh token is required.");
        }

        // Tokens are found by their hash alone; the organisation filter is lifted for these lookups only.
        await using var db = portal.Unscoped();
        var hash = Secrets.Hash(refreshToken);
        var token = await db.AppTokens.IgnoreQueryFilters().Include(t => t.AppLink).SingleOrDefaultAsync(t => t.TokenHash == hash && t.Kind == AppTokenKind.Refresh, cancellationToken).ConfigureAwait(false);
        if (token?.AppLink is null)
        {
            throw new OAuthException("invalid_grant", "The link was removed. Link the app again.");
        }

        // Marking the token used only succeeds while it is unused, so of two requests racing with the same token
        // one wins and the other counts as reuse.
        var now = portal.Now;
        var claimed = token.UsedAt is null
            && await db.AppTokens.IgnoreQueryFilters().Where(t => t.Id == token.Id && t.UsedAt == null)
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.UsedAt, now), cancellationToken).ConfigureAwait(false) == 1;
        if (!claimed)
        {
            var revoked = await db.AppLinks.IgnoreQueryFilters().Where(l => l.Id == token.AppLinkId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            logger.LogWarning("Refresh token of app link {Link} was used twice; the link is revoked", token.AppLinkId);
            if (revoked > 0)
            {
                // Told once, by the request that revoked the link; the portal itself acted.
                db.ChangeTracker.Clear();
                audit.Add(db, token.AppLink.OrganisationId, null, AuditAction.AppLinkRevokedForSafety, token.AppLink.DeviceName);
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }

            throw new OAuthException("invalid_grant", "The link was revoked for safety. Link the app again.");
        }

        if (token.ExpiresAt <= now || !await StillAllowedAsync(db, token.AppLink, cancellationToken).ConfigureAwait(false))
        {
            throw new OAuthException("invalid_grant", "The link has expired. Link the app again.");
        }

        // Earlier access tokens of the link go: only the newest pair is valid.
        await db.AppTokens.Where(t => t.AppLinkId == token.AppLinkId && t.Kind == AppTokenKind.Access).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        var response = IssueTokens(db, token.AppLink);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return response;
    }

    /// <summary>The app link of an access token, or null when the token is unknown, expired or no longer allowed.</summary>
    public async Task<AppPrincipal?> AuthenticateAsync(string? accessToken, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(accessToken) || accessToken.Length > 100)
        {
            return null;
        }

        await using var db = portal.Unscoped();
        var hash = Secrets.Hash(accessToken);
        var token = await db.AppTokens.IgnoreQueryFilters().Include(t => t.AppLink).AsNoTracking()
            .SingleOrDefaultAsync(t => t.TokenHash == hash && t.Kind == AppTokenKind.Access, cancellationToken).ConfigureAwait(false);
        if (token?.AppLink is null || token.ExpiresAt <= portal.Now || !await StillAllowedAsync(db, token.AppLink, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        // Noted at most once a minute, to keep writes down.
        var now = portal.Now;
        await db.AppLinks.IgnoreQueryFilters().Where(l => l.Id == token.AppLinkId && (l.LastSeenAt == null || l.LastSeenAt < now.AddMinutes(-1)))
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.LastSeenAt, now), cancellationToken).ConfigureAwait(false);
        return new AppPrincipal(token.AppLink.Id, token.AppLink.OrganisationId, token.AppLink.UserId);
    }

    /// <summary>Who and what an app link is, for the app to show.</summary>
    public async Task<LinkInfoDto> GetLinkInfoAsync(AppPrincipal app, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        await using var db = portal.For(app.OrganisationId);
        var link = await db.AppLinks.AsNoTracking().SingleOrDefaultAsync(l => l.Id == app.LinkId, cancellationToken).ConfigureAwait(false) ?? throw PortalException.NotFound();
        var user = await db.Users.Include(u => u.Organisation).AsNoTracking().SingleAsync(u => u.Id == link.UserId, cancellationToken).ConfigureAwait(false);
        return new LinkInfoDto(user.Organisation!.Name, user.DisplayName, link.DeviceName, link.CreatedAt);
    }

    /// <summary>The app removes its own link.</summary>
    public async Task UnlinkSelfAsync(AppPrincipal app, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        await using var db = portal.For(app.OrganisationId);
        var link = await db.AppLinks.AsNoTracking().SingleOrDefaultAsync(l => l.Id == app.LinkId, cancellationToken).ConfigureAwait(false);
        if (link is null)
        {
            return;
        }

        await db.AppLinks.Where(l => l.Id == app.LinkId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == link.UserId, cancellationToken).ConfigureAwait(false);
        audit.Add(db, app.OrganisationId, user, AuditAction.AppUnlinked, link.DeviceName);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        logger.LogInformation("App {Link} unlinked itself", app.LinkId);
    }

    /// <summary>The linked apps: all of them for owners, their own for members.</summary>
    public async Task<IReadOnlyList<AppLinkView>> ListAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var (db, user) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            var links = await db.AppLinks.AsNoTracking().Where(l => user.IsOwner || l.UserId == userId).OrderBy(l => l.CreatedAt).ToListAsync(cancellationToken).ConfigureAwait(false);
            var ids = links.Select(l => l.UserId).Distinct().ToList();
            var names = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id) && u.OrganisationId == user.OrganisationId)
                .ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancellationToken).ConfigureAwait(false);
            return [.. links.Select(l => new AppLinkView(l.Id, l.DeviceName, names.GetValueOrDefault(l.UserId) ?? string.Empty, l.UserId, l.CreatedAt, l.LastSeenAt))];
        }
    }

    /// <summary>Removes a link: owners any, members their own. The app is told at its next call.</summary>
    public async Task RemoveAsync(Guid userId, Guid linkId, CancellationToken cancellationToken = default)
    {
        var (db, user) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            var link = await db.AppLinks.AsNoTracking().SingleOrDefaultAsync(l => l.Id == linkId && (user.IsOwner || l.UserId == userId), cancellationToken).ConfigureAwait(false)
                       ?? throw PortalException.NotFound();
            await db.AppLinks.Where(l => l.Id == link.Id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            audit.Add(db, user.OrganisationId, user, AuditAction.AppUnlinked, link.DeviceName);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private TokenResponseDto IssueTokens(Data.PortalDbContext db, AppLink link)
    {
        var access = Secrets.NewToken();
        var refresh = Secrets.NewToken();
        db.AppTokens.Add(new AppToken { AppLink = link, Kind = AppTokenKind.Access, TokenHash = Secrets.Hash(access), ExpiresAt = portal.Now + AppToken.AccessLifetime });
        db.AppTokens.Add(new AppToken { AppLink = link, Kind = AppTokenKind.Refresh, TokenHash = Secrets.Hash(refresh), ExpiresAt = portal.Now + AppToken.RefreshLifetime });
        return new TokenResponseDto(access, "Bearer", (int)AppToken.AccessLifetime.TotalSeconds, refresh);
    }

    // The user who linked the app must still exist, still be allowed to link apps, in a living organisation.
    private static async Task<bool> StillAllowedAsync(Data.PortalDbContext db, AppLink link, CancellationToken cancellationToken)
    {
        var user = await db.Users.Include(u => u.Organisation).AsNoTracking().SingleOrDefaultAsync(u => u.Id == link.UserId, cancellationToken).ConfigureAwait(false);
        return user is { MayLinkApps: true, Organisation.DeletionRequestedAt: null } && user.OrganisationId == link.OrganisationId;
    }
}
