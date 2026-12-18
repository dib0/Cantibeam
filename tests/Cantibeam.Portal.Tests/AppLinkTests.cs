using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Security;
using Cantibeam.Portal.Services.Sync;
using Cantibeam.Sync.Contracts;

namespace Cantibeam.Portal.Tests;

public sealed class AppLinkTests
{
    private const string Redirect = "http://127.0.0.1:5000/callback";
    private static readonly string Verifier = new('v', 50);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("http://127.0.0.1:5000/callback", true)]
    [InlineData("http://[::1]:5000/callback", true)]
    [InlineData("http://localhost:5000/callback", false)]
    [InlineData("https://127.0.0.1/callback", false)]
    [InlineData("http://evil.example/callback", false)]
    [InlineData("http://127.0.0.1:5000/callback?x=1", false)]
    [InlineData("http://user@127.0.0.1:5000/callback", false)]
    [InlineData("not a url", false)]
    [InlineData(null, false)]
    public void Only_loopback_redirects_are_allowed(string? uri, bool allowed) => Assert.Equal(allowed, AppLinkService.IsAllowedRedirect(uri));

    [Fact]
    public void Authorisation_requests_are_checked()
    {
        var challenge = Secrets.PkceChallenge(Verifier);
        AppLinkService.ValidateRequest(SyncApi.DesktopClientId, Redirect, "code", challenge, "S256");
        Assert.Equal("unauthorized_client", Assert.Throws<OAuthException>(() => AppLinkService.ValidateRequest("other", Redirect, "code", challenge, "S256")).Error);
        Assert.Equal("invalid_request", Assert.Throws<OAuthException>(() => AppLinkService.ValidateRequest(SyncApi.DesktopClientId, "https://evil/", "code", challenge, "S256")).Error);
        Assert.Equal("unsupported_response_type", Assert.Throws<OAuthException>(() => AppLinkService.ValidateRequest(SyncApi.DesktopClientId, Redirect, "token", challenge, "S256")).Error);
        Assert.Equal("invalid_request", Assert.Throws<OAuthException>(() => AppLinkService.ValidateRequest(SyncApi.DesktopClientId, Redirect, "code", challenge, "plain")).Error);
        Assert.Equal("invalid_request", Assert.Throws<OAuthException>(() => AppLinkService.ValidateRequest(SyncApi.DesktopClientId, Redirect, "code", "short", "S256")).Error);
    }

    [Fact]
    public async Task An_owner_links_an_app_which_then_authenticates_and_refreshes()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var (app, tokens) = await portal.LinkAppAsync(owner, "Beamer PC");
        Assert.Equal(owner.OrganisationId, app.OrganisationId);
        Assert.Equal("Bearer", tokens.TokenType);
        Assert.Equal(3600, tokens.ExpiresIn);

        var info = await portal.Links.GetLinkInfoAsync(app, Ct);
        Assert.Equal(("St. Example", "Olivia Owner", "Beamer PC"), (info.OrganisationName, info.UserName, info.DeviceName));
        var listed = Assert.Single(await portal.Links.ListAsync(owner.Id, Ct));
        Assert.Equal("Beamer PC", listed.DeviceName);

        var refreshed = await portal.Links.RefreshAsync(tokens.RefreshToken, SyncApi.DesktopClientId, Ct);
        Assert.Null(await portal.Links.AuthenticateAsync(tokens.AccessToken, Ct));
        Assert.NotNull(await portal.Links.AuthenticateAsync(refreshed.AccessToken, Ct));

        // The old refresh token again: it leaked, so the link goes.
        var reused = await Assert.ThrowsAsync<OAuthException>(() => portal.Links.RefreshAsync(tokens.RefreshToken, SyncApi.DesktopClientId, Ct));
        Assert.Equal("invalid_grant", reused.Error);
        Assert.Null(await portal.Links.AuthenticateAsync(refreshed.AccessToken, Ct));
        Assert.Empty(await portal.Links.ListAsync(owner.Id, Ct));
    }

    [Fact]
    public async Task A_refresh_whose_answer_was_lost_can_be_tried_again()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var (_, tokens) = await portal.LinkAppAsync(owner, "Beamer PC");

        // The answer never arrived (twice in a row): a minute later the app sends the same token again.
        var lost = await portal.Links.RefreshAsync(tokens.RefreshToken, SyncApi.DesktopClientId, Ct);
        portal.Clock.Advance(TimeSpan.FromMinutes(1));
        var lostAgain = await portal.Links.RefreshAsync(tokens.RefreshToken, SyncApi.DesktopClientId, Ct);
        portal.Clock.Advance(TimeSpan.FromMinutes(10));
        var retried = await portal.Links.RefreshAsync(tokens.RefreshToken, SyncApi.DesktopClientId, Ct);
        Assert.NotNull(await portal.Links.AuthenticateAsync(retried.AccessToken, Ct));
        Assert.Null(await portal.Links.AuthenticateAsync(lost.AccessToken, Ct));
        Assert.Single(await portal.Links.ListAsync(owner.Id, Ct));

        // The withdrawn tokens no longer work; the new ones do.
        await Assert.ThrowsAsync<OAuthException>(() => portal.Links.RefreshAsync(lost.RefreshToken, SyncApi.DesktopClientId, Ct));
        await Assert.ThrowsAsync<OAuthException>(() => portal.Links.RefreshAsync(lostAgain.RefreshToken, SyncApi.DesktopClientId, Ct));
        var next = await portal.Links.RefreshAsync(retried.RefreshToken, SyncApi.DesktopClientId, Ct);
        Assert.Single(await portal.Links.ListAsync(owner.Id, Ct));

        // Once the new token was used, the old one coming back is reuse: the link goes.
        portal.Clock.Advance(TimeSpan.FromMinutes(1));
        await Assert.ThrowsAsync<OAuthException>(() => portal.Links.RefreshAsync(tokens.RefreshToken, SyncApi.DesktopClientId, Ct));
        Assert.Null(await portal.Links.AuthenticateAsync(next.AccessToken, Ct));
        Assert.Empty(await portal.Links.ListAsync(owner.Id, Ct));
    }

    [Fact]
    public async Task A_refresh_token_sent_again_after_an_hour_revokes_the_link()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var (_, tokens) = await portal.LinkAppAsync(owner);
        await portal.Links.RefreshAsync(tokens.RefreshToken, SyncApi.DesktopClientId, Ct);
        portal.Clock.Advance(AppLinkService.LostAnswerWindow + TimeSpan.FromMinutes(1));
        await Assert.ThrowsAsync<OAuthException>(() => portal.Links.RefreshAsync(tokens.RefreshToken, SyncApi.DesktopClientId, Ct));
        Assert.Empty(await portal.Links.ListAsync(owner.Id, Ct));
    }

    [Fact]
    public async Task Access_tokens_expire_after_an_hour()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var (_, tokens) = await portal.LinkAppAsync(owner);
        portal.Clock.Advance(TimeSpan.FromMinutes(61));
        Assert.Null(await portal.Links.AuthenticateAsync(tokens.AccessToken, Ct));
        Assert.NotNull(await portal.Links.AuthenticateAsync((await portal.Links.RefreshAsync(tokens.RefreshToken, SyncApi.DesktopClientId, Ct)).AccessToken, Ct));
        portal.Clock.Advance(TimeSpan.FromDays(91));
        Assert.Null(await portal.Links.AuthenticateAsync(tokens.AccessToken, Ct));
    }

    [Fact]
    public async Task A_code_or_refresh_token_sent_twice_at_once_gives_tokens_once()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var code = await portal.Links.CreateCodeAsync(owner.Id, "PC", Redirect, Secrets.PkceChallenge(Verifier), Ct);
        var exchanges = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => Outcome(() => portal.Links.ExchangeCodeAsync(code, Verifier, Redirect, SyncApi.DesktopClientId, Ct)))));
        var tokens = Assert.Single(exchanges, e => e is not null)!;
        Assert.Single(await portal.Links.ListAsync(owner.Id, Ct));

        // Of refreshes racing with one token, one may win; the others count as reuse and revoke the link.
        var refreshes = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => Outcome(() => portal.Links.RefreshAsync(tokens.RefreshToken, SyncApi.DesktopClientId, Ct)))));
        Assert.True(refreshes.Count(r => r is not null) <= 1);
        Assert.Empty(await portal.Links.ListAsync(owner.Id, Ct));
    }

    // The tokens, or null when the portal refused with an OAuth error.
    private static async Task<TokenResponseDto?> Outcome(Func<Task<TokenResponseDto>> call)
    {
        try
        {
            return await call();
        }
        catch (OAuthException)
        {
            return null;
        }
    }

    [Fact]
    public async Task Codes_are_used_once_and_bound_to_the_verifier_and_redirect()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var challenge = Secrets.PkceChallenge(Verifier);
        var code = await portal.Links.CreateCodeAsync(owner.Id, "PC", Redirect, challenge, Ct);
        var wrong = await Assert.ThrowsAsync<OAuthException>(() => portal.Links.ExchangeCodeAsync(code, new string('w', 50), Redirect, SyncApi.DesktopClientId, Ct));
        Assert.Equal("invalid_grant", wrong.Error);
        // A failed try used the code up.
        await Assert.ThrowsAsync<OAuthException>(() => portal.Links.ExchangeCodeAsync(code, Verifier, Redirect, SyncApi.DesktopClientId, Ct));

        code = await portal.Links.CreateCodeAsync(owner.Id, "PC", Redirect, challenge, Ct);
        await Assert.ThrowsAsync<OAuthException>(() => portal.Links.ExchangeCodeAsync(code, Verifier, "http://127.0.0.1:6000/callback", SyncApi.DesktopClientId, Ct));

        code = await portal.Links.CreateCodeAsync(owner.Id, "PC", Redirect, challenge, Ct);
        portal.Clock.Advance(TimeSpan.FromMinutes(3));
        await Assert.ThrowsAsync<OAuthException>(() => portal.Links.ExchangeCodeAsync(code, Verifier, Redirect, SyncApi.DesktopClientId, Ct));

        Assert.Equal("invalid_client", (await Assert.ThrowsAsync<OAuthException>(() => portal.Links.ExchangeCodeAsync(code, Verifier, Redirect, "other", Ct))).Error);
        Assert.Equal("invalid_request", (await Assert.ThrowsAsync<OAuthException>(() => portal.Links.ExchangeCodeAsync(null, Verifier, Redirect, SyncApi.DesktopClientId, Ct))).Error);
        Assert.Equal("invalid_request", (await Assert.ThrowsAsync<OAuthException>(() => portal.Links.ExchangeCodeAsync(code, "short", Redirect, SyncApi.DesktopClientId, Ct))).Error);
        Assert.Equal("invalid_client", (await Assert.ThrowsAsync<OAuthException>(() => portal.Links.RefreshAsync("x", "other", Ct))).Error);
        Assert.Equal("invalid_request", (await Assert.ThrowsAsync<OAuthException>(() => portal.Links.RefreshAsync(null, SyncApi.DesktopClientId, Ct))).Error);
        Assert.Equal("invalid_grant", (await Assert.ThrowsAsync<OAuthException>(() => portal.Links.RefreshAsync("unknown", SyncApi.DesktopClientId, Ct))).Error);
        await Assert.ThrowsAsync<OAuthException>(() => portal.Links.CreateCodeAsync(owner.Id, "PC", "https://evil/", challenge, Ct));
        Assert.Null(await portal.Links.AuthenticateAsync(null, Ct));
        Assert.Null(await portal.Links.AuthenticateAsync("unknown", Ct));
    }

    [Fact]
    public async Task Members_link_apps_only_when_an_owner_allows_it()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner);
        var challenge = Secrets.PkceChallenge(Verifier);
        var refused = await Assert.ThrowsAsync<PortalException>(() => portal.Links.CreateCodeAsync(member.Id, "PC", Redirect, challenge, Ct));
        Assert.Equal(PortalErrorKind.Forbidden, refused.Kind);

        await portal.Members.SetCanLinkAppsAsync(owner.Id, member.Id, true, Ct);
        var code = await portal.Links.CreateCodeAsync(member.Id, "Member PC", Redirect, challenge, Ct);
        // Allowed when the code was made, not any more when it is exchanged.
        await portal.Members.SetCanLinkAppsAsync(owner.Id, member.Id, false, Ct);
        await Assert.ThrowsAsync<OAuthException>(() => portal.Links.ExchangeCodeAsync(code, Verifier, Redirect, SyncApi.DesktopClientId, Ct));

        await portal.Members.SetCanLinkAppsAsync(owner.Id, member.Id, true, Ct);
        var (memberApp, memberTokens) = await portal.LinkAppAsync(member, "Member PC");
        await portal.LinkAppAsync(owner, "Owner PC");
        Assert.Single(await portal.Links.ListAsync(member.Id, Ct));
        Assert.Equal(2, (await portal.Links.ListAsync(owner.Id, Ct)).Count);

        var ownerLink = (await portal.Links.ListAsync(owner.Id, Ct)).Single(l => l.DeviceName == "Owner PC");
        await Assert.ThrowsAsync<PortalException>(() => portal.Links.RemoveAsync(member.Id, ownerLink.Id, Ct));
        await portal.Links.RemoveAsync(owner.Id, memberApp.LinkId, Ct);
        Assert.Null(await portal.Links.AuthenticateAsync(memberTokens.AccessToken, Ct));
        await Assert.ThrowsAsync<OAuthException>(() => portal.Links.RefreshAsync(memberTokens.RefreshToken, SyncApi.DesktopClientId, Ct));
    }

    [Fact]
    public async Task An_app_can_unlink_itself_and_links_stop_with_a_deleted_organisation()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var (app, tokens) = await portal.LinkAppAsync(owner);
        await portal.Links.UnlinkSelfAsync(app, Ct);
        Assert.Null(await portal.Links.AuthenticateAsync(tokens.AccessToken, Ct));

        (_, tokens) = await portal.LinkAppAsync(owner);
        await portal.Organisations.RequestDeletionAsync(owner.Id, Ct);
        Assert.Null(await portal.Links.AuthenticateAsync(tokens.AccessToken, Ct));
        await Assert.ThrowsAsync<OAuthException>(() => portal.Links.RefreshAsync(tokens.RefreshToken, SyncApi.DesktopClientId, Ct));
    }
}
