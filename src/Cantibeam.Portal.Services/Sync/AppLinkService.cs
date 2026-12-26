using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Security;
using Cantibeam.Sync.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Cantibeam.Portal.Services.Sync;

/// <summary>A linked app or assistant as listed for owners (all) or members (their own).</summary>
public sealed record AppLinkView(Guid Id, string DeviceName, string UserName, Guid UserId, DateTimeOffset CreatedAt, DateTimeOffset? LastSeenAt, AppLinkKind Kind = AppLinkKind.Desktop);

/// <summary>The app link an API call is made for, after its access token was checked.</summary>
public sealed record AppPrincipal(Guid LinkId, Guid OrganisationId, Guid UserId, AppLinkKind Kind = AppLinkKind.Desktop);

/// <summary>A checked authorisation request: who asks, and for what.</summary>
/// <param name="Kind">The desktop app, or an AI assistant.</param>
/// <param name="ClientName">The assistant's registered name (the desktop app's name for the desktop app).</param>
/// <param name="RedirectHost">Where the browser goes back to after the decision.</param>
public sealed record ConsentRequest(AppLinkKind Kind, string ClientName, string RedirectHost);

/// <summary>A registered AI client, as the registration endpoint answers (RFC 7591 section 3.2.1).</summary>
public sealed record RegisteredClient(string ClientId, string ClientName, IReadOnlyList<string> RedirectUris, DateTimeOffset IssuedAt);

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
    /// True for a redirect address an AI client may register: https anywhere, or http on this computer (for
    /// assistants that run locally). Never with a fragment or a user name in it.
    /// </summary>
    public static bool IsAllowedAssistantRedirect(string? redirectUri) =>
        redirectUri is { Length: <= 400 }
        && Uri.TryCreate(redirectUri, UriKind.Absolute, out var uri)
        && string.IsNullOrEmpty(uri.Fragment) && string.IsNullOrEmpty(uri.UserInfo)
        && (uri.Scheme == Uri.UriSchemeHttps
            || (uri.Scheme == Uri.UriSchemeHttp && (uri.Host is "127.0.0.1" or "[::1]" or "localhost")));

    /// <summary>
    /// Registers an AI system (OAuth dynamic client registration, RFC 7591). Anyone may register: a client gets
    /// nothing until a member approves it, and codes only ever go to the addresses it registered.
    /// </summary>
    public async Task<RegisteredClient> RegisterClientAsync(string? clientName, IReadOnlyList<string>? redirectUris, CancellationToken cancellationToken = default)
    {
        var uris = (redirectUris ?? []).Select(u => u?.Trim() ?? string.Empty).Distinct(StringComparer.Ordinal).ToList();
        if (uris.Count is 0 or > OAuthClient.MaxRedirectUris)
        {
            throw new OAuthException("invalid_redirect_uri", $"Register between 1 and {OAuthClient.MaxRedirectUris} redirect addresses.");
        }

        if (uris.FirstOrDefault(u => !IsAllowedAssistantRedirect(u)) is { } bad)
        {
            throw new OAuthException("invalid_redirect_uri", $"'{bad}' is not allowed: use https, or http on this computer.");
        }

        var name = string.Concat((clientName ?? string.Empty).Where(c => !char.IsControl(c))).Trim();
        if (name.Length == 0)
        {
            name = new Uri(uris[0]).Host;
        }

        var client = new OAuthClient
        {
            ClientId = "mcp-" + Secrets.NewToken()[..32],
            Name = name.Length <= 100 ? name : name[..100],
            RedirectUris = string.Join('\n', uris),
            CreatedAt = portal.Now,
        };
        await using var db = portal.Unscoped();
        db.OAuthClients.Add(client);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        logger.LogInformation("AI client {Client} registered", client.ClientId);
        return new RegisteredClient(client.ClientId, client.Name, client.RedirectUriList, client.CreatedAt);
    }

    /// <summary>
    /// Checks an authorisation request before the consent page is shown, for the desktop app or a registered AI
    /// client. Throws <see cref="OAuthException"/> for a request that must not be answered with a redirect (bad
    /// client or redirect address).
    /// </summary>
    public async Task<ConsentRequest> ValidateRequestAsync(
        string? clientId, string? redirectUri, string? responseType, string? codeChallenge, string? codeChallengeMethod, CancellationToken cancellationToken = default)
    {
        if (clientId == SyncApi.DesktopClientId)
        {
            ValidateRequest(clientId, redirectUri, responseType, codeChallenge, codeChallengeMethod);
            return new ConsentRequest(AppLinkKind.Desktop, "Cantibeam", new Uri(redirectUri!).Host);
        }

        if (clientId == MemberApi.MobileClientId)
        {
            // The mobile app has one address, of its own scheme: the phone hands it to the app and to nothing else.
            if (redirectUri != MemberApi.MobileRedirect)
            {
                throw new OAuthException("invalid_request", "The redirect address is not the Cantibeam mobile app's.");
            }

            CheckCodeRequest(responseType, codeChallenge, codeChallengeMethod);
            return new ConsentRequest(AppLinkKind.Mobile, "Cantibeam", string.Empty);
        }

        if (clientId == MemberApi.BridgeClientId)
        {
            // A bridge has no address at all: its code is shown to the member, who hands it over.
            if (redirectUri != MemberApi.BridgeRedirect)
            {
                throw new OAuthException("invalid_request", "The redirect address is not a chat bridge's.");
            }

            CheckCodeRequest(responseType, codeChallenge, codeChallengeMethod);
            return new ConsentRequest(AppLinkKind.Bridge, "Cantibeam", string.Empty);
        }

        var client = await FindClientAsync(clientId, cancellationToken).ConfigureAwait(false)
                     ?? throw new OAuthException("unauthorized_client", "Unknown client.");
        if (redirectUri is null || !client.RedirectUriList.Contains(redirectUri, StringComparer.Ordinal))
        {
            throw new OAuthException("invalid_request", "The redirect address was not registered by this client.");
        }

        CheckCodeRequest(responseType, codeChallenge, codeChallengeMethod);
        return new ConsentRequest(AppLinkKind.Assistant, client.Name, new Uri(redirectUri).Host);
    }

    /// <summary>
    /// Checks an authorisation request of the desktop app before the consent page is shown. Throws
    /// <see cref="OAuthException"/> for a request that must not be answered with a redirect.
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

        CheckCodeRequest(responseType, codeChallenge, codeChallengeMethod);
    }

    private static void CheckCodeRequest(string? responseType, string? codeChallenge, string? codeChallengeMethod)
    {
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
    public Task<string> CreateCodeAsync(Guid userId, string deviceName, string redirectUri, string codeChallenge, CancellationToken cancellationToken = default) =>
        CreateCodeAsync(userId, deviceName, redirectUri, codeChallenge, SyncApi.DesktopClientId, cancellationToken);

    /// <summary>
    /// As <see cref="CreateCodeAsync(Guid, string, string, string, CancellationToken)"/>, for the desktop app or a
    /// registered AI client (whose registered name is used instead of <paramref name="deviceName"/>).
    /// </summary>
    public async Task<string> CreateCodeAsync(
        Guid userId, string deviceName, string redirectUri, string codeChallenge, string clientId, CancellationToken cancellationToken = default)
    {
        var request = await ValidateRequestAsync(clientId, redirectUri, "code", codeChallenge, "S256", cancellationToken).ConfigureAwait(false);
        var name = request.Kind == AppLinkKind.Assistant
            ? request.ClientName
            : Organisations.OrganisationService.RequireText(deviceName, 100, "Enter a name for this computer.");
        var (db, user) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            if (request.Kind == AppLinkKind.Desktop && !user.MayLinkApps)
            {
                throw new PortalException(PortalErrorKind.Forbidden, "Only owners, and members an owner allowed, can link a Cantibeam app.");
            }

            if (request.Kind == AppLinkKind.Assistant && user.Organisation?.McpEnabled != true)
            {
                throw new PortalException(PortalErrorKind.Forbidden, "AI assistants are not turned on for your organisation. Ask an owner to turn them on.");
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
                ClientId = clientId,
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
        var kind = KindOf(clientId);
        var assistant = kind == AppLinkKind.Assistant;
        if (assistant && await FindClientAsync(clientId, cancellationToken).ConfigureAwait(false) is null)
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
        if (stored.RedirectUri != redirectUri || (stored.ClientId.Length == 0 ? SyncApi.DesktopClientId : stored.ClientId) != clientId
            || !Secrets.FixedTimeEquals(Secrets.PkceChallenge(codeVerifier!), stored.CodeChallenge))
        {
            throw new OAuthException("invalid_grant", "The code does not belong to this request.");
        }

        var user = await db.Users.Include(u => u.Organisation).SingleOrDefaultAsync(u => u.Id == stored.UserId, cancellationToken).ConfigureAwait(false);
        if (user is null || user.OrganisationId != stored.OrganisationId || !MayUse(user, kind))
        {
            throw new OAuthException("invalid_grant", "This account may not link apps.");
        }

        var link = new AppLink
        {
            OrganisationId = user.OrganisationId,
            UserId = user.Id,
            DeviceName = stored.DeviceName,
            Kind = kind,
            ClientId = assistant ? clientId : null,
            CreatedAt = portal.Now,
            LastSeenAt = portal.Now,
        };
        if (assistant)
        {
            var now = portal.Now;
            await db.OAuthClients.Where(c => c.ClientId == clientId).ExecuteUpdateAsync(u => u.SetProperty(c => c.LastUsedAt, now), cancellationToken).ConfigureAwait(false);
        }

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
        if (KindOf(clientId) == AppLinkKind.Assistant && await FindClientAsync(clientId, cancellationToken).ConfigureAwait(false) is null)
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

        // A token is only refreshed by the client it was issued to; checked before the token is used up.
        if (clientId != ClientIdOf(token.AppLink))
        {
            throw new OAuthException("invalid_client", "Unknown client.");
        }

        // Marking the token used only succeeds while it is unused, so of two requests racing with the same token
        // one wins and the other counts as reuse.
        var now = portal.Now;
        var claimed = token.UsedAt is null
            && await db.AppTokens.IgnoreQueryFilters().Where(t => t.Id == token.Id && t.UsedAt == null)
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.UsedAt, now), cancellationToken).ConfigureAwait(false) == 1;
        if (!claimed && await ReplacesLostAnswerAsync(db, token, now, cancellationToken).ConfigureAwait(false))
        {
            logger.LogInformation("App link {Link} refreshed again with its previous token; the answer to the first refresh was lost", token.AppLinkId);
            claimed = true;
        }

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
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            // A request racing with the same token saw it used and revoked the link before these tokens were saved.
            if (!await LinkExistsAsync(token.AppLinkId).ConfigureAwait(false))
            {
                throw new OAuthException("invalid_grant", "The link was revoked for safety. Link the app again.");
            }

            throw;
        }

        return response;
    }

    /// <summary>How long after a refresh its token may be sent again because the answer never arrived.</summary>
    public static readonly TimeSpan LostAnswerWindow = TimeSpan.FromHours(1);

    /// <summary>A token sent again sooner than this after its refresh is racing, not retrying: that counts as reuse.</summary>
    public static readonly TimeSpan LostAnswerMinDelay = TimeSpan.FromSeconds(10);

    // The answer to a refresh can be lost after the portal used the token (the connection dropped, the app closed),
    // and the app then still holds that token. When it comes again a little later, and the refresh token issued for
    // it was never used, that one is withdrawn and new tokens are issued instead of revoking the link. A token used
    // after it, or requests racing within seconds, still count as reuse.
    private static async Task<bool> ReplacesLostAnswerAsync(Data.PortalDbContext db, AppToken token, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (token.UsedAt is not { } used || now - used > LostAnswerWindow || now - used < LostAnswerMinDelay)
        {
            return false;
        }

        var unused = await db.AppTokens.IgnoreQueryFilters()
            .Where(t => t.AppLinkId == token.AppLinkId && t.Kind == AppTokenKind.Refresh && t.UsedAt == null)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        // Exactly one unused refresh token, issued by the refresh that used this one, and no other token used since.
        if (unused is not [var issued] || (issued.ExpiresAt - AppToken.RefreshLifetime - used).Duration() > TimeSpan.FromMinutes(1)
            || await db.AppTokens.IgnoreQueryFilters()
                .AnyAsync(t => t.AppLinkId == token.AppLinkId && t.Kind == AppTokenKind.Refresh && t.Id != token.Id && t.UsedAt != null && t.UsedAt >= used, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        if (await db.AppTokens.IgnoreQueryFilters().Where(t => t.Id == issued.Id && t.UsedAt == null)
                .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false) != 1)
        {
            return false;
        }

        // Used again now: should this answer get lost too, the next try is measured from here.
        await db.AppTokens.IgnoreQueryFilters().Where(t => t.Id == token.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.UsedAt, now), cancellationToken).ConfigureAwait(false);
        return true;
    }

    // Asked in a fresh context: the one that failed to save still holds the rejected changes.
    private async Task<bool> LinkExistsAsync(Guid linkId)
    {
        await using var db = portal.Unscoped();
        return await db.AppLinks.IgnoreQueryFilters().AnyAsync(l => l.Id == linkId, CancellationToken.None).ConfigureAwait(false);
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
        return new AppPrincipal(token.AppLink.Id, token.AppLink.OrganisationId, token.AppLink.UserId, token.AppLink.Kind);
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
            return [.. links.Select(l => new AppLinkView(l.Id, l.DeviceName, names.GetValueOrDefault(l.UserId) ?? string.Empty, l.UserId, l.CreatedAt, l.LastSeenAt, l.Kind))];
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

    /// <summary>
    /// Removes registered AI clients that no link uses and that were not used for
    /// <see cref="OAuthClient.UnusedLifetime"/>. Returns how many.
    /// </summary>
    public async Task<int> PurgeUnusedClientsAsync(CancellationToken cancellationToken = default)
    {
        await using var db = portal.Unscoped();
        var before = portal.Now - OAuthClient.UnusedLifetime;
        var inUse = db.AppLinks.IgnoreQueryFilters().Where(l => l.ClientId != null).Select(l => l.ClientId);
        return await db.OAuthClients
            .Where(c => !inUse.Contains(c.ClientId) && (c.LastUsedAt ?? c.CreatedAt) < before)
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<OAuthClient?> FindClientAsync(string? clientId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(clientId) || clientId.Length > 64)
        {
            return null;
        }

        await using var db = portal.Unscoped();
        return await db.OAuthClients.AsNoTracking().SingleOrDefaultAsync(c => c.ClientId == clientId, cancellationToken).ConfigureAwait(false);
    }

    // Desktop apps need the right to link apps; assistants need the organisation to have turned them on. The mobile
    // app shows a member what the portal's pages show them, so every member may use it; a chat bridge only reaches
    // the member's own chats, so the same goes for it.
    private static bool MayUse(PortalUser user, AppLinkKind kind) =>
        user.Organisation is { IsOpen: true } organisation
        && kind switch
        {
            AppLinkKind.Assistant => organisation.McpEnabled,
            AppLinkKind.Mobile or AppLinkKind.Bridge => true,
            _ => user.MayLinkApps,
        };

    // The two apps of Cantibeam itself and a chat bridge have a fixed client id; any other is a registered AI client.
    private static AppLinkKind KindOf(string? clientId) => clientId switch
    {
        SyncApi.DesktopClientId => AppLinkKind.Desktop,
        MemberApi.MobileClientId => AppLinkKind.Mobile,
        MemberApi.BridgeClientId => AppLinkKind.Bridge,
        _ => AppLinkKind.Assistant,
    };

    private static string? ClientIdOf(AppLink link) => link.Kind switch
    {
        AppLinkKind.Assistant => link.ClientId,
        AppLinkKind.Mobile => MemberApi.MobileClientId,
        AppLinkKind.Bridge => MemberApi.BridgeClientId,
        _ => SyncApi.DesktopClientId,
    };

    // The user who linked the app must still exist and still be allowed to use it, in a living organisation.
    private static async Task<bool> StillAllowedAsync(Data.PortalDbContext db, AppLink link, CancellationToken cancellationToken)
    {
        var user = await db.Users.Include(u => u.Organisation).AsNoTracking().SingleOrDefaultAsync(u => u.Id == link.UserId, cancellationToken).ConfigureAwait(false);
        return user is not null && user.OrganisationId == link.OrganisationId && MayUse(user, link.Kind);
    }
}
