using System.Text;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Administration;
using Cantibeam.Portal.Services.Mail;
using Cantibeam.Portal.Services.Security;
using Microsoft.EntityFrameworkCore;

namespace Cantibeam.Portal.Tests;

/// <summary>The account of the person who runs the portal: set-up by mailed link, sign-in with password and code.</summary>
public sealed class AdministratorAccountTests
{
    public const string Email = "admin@example.org";
    public const string Password = "a long admin password";

    private static readonly Uri Base = new("https://portal.test/");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static Task<PortalFixture> PortalAsync(string? publicUrl = "https://portal.test", string adminEmail = " Admin@Example.org ", string adminHost = "") =>
        PortalFixture.CreateAsync(s =>
        {
            s["Portal:AdminEmail"] = adminEmail;
            s["Portal:AdminHost"] = adminHost;
            s["Portal:PublicUrl"] = publicUrl;
        });

    /// <summary>The token in the set-up link last mailed.</summary>
    public static string SetupToken(FakeMail mail) => mail.Sent.Last(m => m.Link?.AbsolutePath == "/admin/setup").Link!.Query.Split("token=")[1];

    /// <summary>Sets the account up through the mailed link and signs in; the clock moves on a minute.</summary>
    public static async Task<AdminSession> SetUpAsync(PortalFixture portal)
    {
        var accounts = portal.Get<AdministratorAccounts>();
        await accounts.EnsureAsync(Ct);
        var token = SetupToken(portal.Mail);
        var setup = await accounts.GetSetupAsync(token, Ct);
        await accounts.CompleteSetupAsync(token, Password, WebFixture.Totp(setup!.Key, portal.Clock.GetUtcNow()), Ct);
        portal.Clock.Advance(TimeSpan.FromMinutes(1));
        var (result, session) = await accounts.SignInAsync(Email, Password, WebFixture.Totp(setup.Key, portal.Clock.GetUtcNow()), Ct);
        Assert.Equal(AdminSignIn.Succeeded, result);
        portal.Clock.Advance(TimeSpan.FromMinutes(1));
        return session!;
    }

    [Fact]
    public void Codes_follow_the_standard()
    {
        // The test secret and times of RFC 6238, appendix B (its eight-digit codes, last six digits).
        var secret = Encoding.ASCII.GetBytes("12345678901234567890");
        Assert.Equal("287082", Totp.Code(secret, Totp.StepAt(DateTimeOffset.FromUnixTimeSeconds(59))));
        Assert.Equal("081804", Totp.Code(secret, Totp.StepAt(DateTimeOffset.FromUnixTimeSeconds(1111111109))));
        Assert.Equal("005924", Totp.Code(secret, Totp.StepAt(DateTimeOffset.FromUnixTimeSeconds(1234567890))));
        Assert.Equal("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", Totp.Base32(secret));
        Assert.Equal("GE", Totp.Base32([0x31]));
        Assert.Equal(
            "otpauth://totp/Cantibeam%20Portal:a%40b.org?secret=GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ&issuer=Cantibeam%20Portal&digits=6",
            Totp.SetupUri("Cantibeam Portal", "a@b.org", secret).AbsoluteUri);
    }

    [Fact]
    public void A_code_counts_around_its_time_and_only_once()
    {
        var secret = Encoding.ASCII.GetBytes("12345678901234567890");
        var now = new DateTimeOffset(2026, 12, 6, 9, 0, 10, TimeSpan.Zero);
        var step = Totp.StepAt(now);
        var code = Totp.Code(secret, step);
        Assert.Equal(step, Totp.Verify(secret, code, now));
        Assert.Equal(step, Totp.Verify(secret, $" {code[..3]} {code[3..]}-", now));
        // A clock half a minute off still works; a minute off does not.
        Assert.Equal(step, Totp.Verify(secret, code, now + Totp.Step));
        Assert.Equal(step, Totp.Verify(secret, code, now - Totp.Step));
        Assert.Null(Totp.Verify(secret, code, now + Totp.Step * 2));
        // A code that was used, or an older one, is refused.
        Assert.Null(Totp.Verify(secret, code, now, usedStep: step));
        Assert.Null(Totp.Verify(secret, Totp.Code(secret, step - 1), now, usedStep: step));
        Assert.Equal(step + 1, Totp.Verify(secret, Totp.Code(secret, step + 1), now, usedStep: step));
        foreach (var wrong in new[] { null, string.Empty, "12345", "1234567", "12345a", "١٢٣٤٥٦" })
        {
            Assert.Null(Totp.Verify(secret, wrong, now));
        }

        Assert.Null(Totp.Verify(secret, Totp.Code(Encoding.ASCII.GetBytes("another secret of 20b"), step), now));
    }

    [Fact]
    public async Task Without_an_address_in_the_settings_there_is_no_administrator()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var accounts = portal.Get<AdministratorAccounts>();
        await accounts.EnsureAsync(Ct);
        Assert.False(accounts.Enabled);
        Assert.Empty(portal.Mail.Sent);
        await accounts.RequestSetupLinkAsync(string.Empty, Base, "en", Ct);
        Assert.Empty(portal.Mail.Sent);
        Assert.Null(await accounts.GetSetupAsync("some-token", Ct));
        Assert.Equal((AdminSignIn.Failed, null), await accounts.SignInAsync(string.Empty, "x", "123456", Ct));
        Assert.Null(await accounts.FindSessionAsync(Guid.NewGuid(), "stamp", Ct));
        var refused = await Assert.ThrowsAsync<PortalException>(() => accounts.RequireAsync(Guid.NewGuid(), Ct));
        Assert.Equal(PortalErrorKind.Forbidden, refused.Kind);
        await using var db = portal.Portal.Unscoped();
        Assert.Empty(await db.Administrators.ToListAsync(Ct));
    }

    [Fact]
    public async Task A_new_administrator_is_mailed_a_link_and_sets_a_password_and_an_authenticator_app()
    {
        await using var portal = await PortalAsync();
        var accounts = portal.Get<AdministratorAccounts>();
        Assert.True(accounts.Enabled);
        Assert.Equal(Email, accounts.Email);
        await accounts.EnsureAsync(Ct);
        var mail = Assert.Single(portal.Mail.Sent);
        Assert.Equal(Email, mail.To);
        Assert.StartsWith("https://portal.test/admin/setup?token=", mail.Link!.AbsoluteUri, StringComparison.Ordinal);
        // Starting again does not mail again while the link is open.
        await accounts.EnsureAsync(Ct);
        Assert.Single(portal.Mail.Sent);

        // Until the set-up is done, nothing opens.
        Assert.Equal(AdminSignIn.Failed, (await accounts.SignInAsync(Email, Password, "123456", Ct)).Result);
        var token = SetupToken(portal.Mail);
        Assert.Null(await accounts.GetSetupAsync(token + "x", Ct));
        Assert.Null(await accounts.GetSetupAsync(null, Ct));
        Assert.Null(await accounts.GetSetupAsync(new string('x', 101), Ct));
        var setup = await accounts.GetSetupAsync(token, Ct);
        Assert.Equal(Email, setup!.Email);
        Assert.Equal(32, setup.Key.Length);
        Assert.Contains("secret=" + setup.Key, setup.AuthenticatorUri.Query, StringComparison.Ordinal);
        // The same link shows the same key again (after a wrong code, or when a mail scanner opened it first).
        Assert.Equal(setup.Key, (await accounts.GetSetupAsync(token, Ct))!.Key);

        var code = WebFixture.Totp(setup.Key, portal.Clock.GetUtcNow());
        foreach (var weak in new[] { null, "short", "aaaaaaaaaaaaaaaa" })
        {
            var refused = await Assert.ThrowsAsync<PortalException>(() => accounts.CompleteSetupAsync(token, weak, code, Ct));
            Assert.StartsWith("Choose a password", refused.Message, StringComparison.Ordinal);
        }

        Assert.StartsWith("This code is not right", (await Assert.ThrowsAsync<PortalException>(() => accounts.CompleteSetupAsync(token, Password, "000000", Ct))).Message, StringComparison.Ordinal);
        Assert.StartsWith("This link is no longer valid", (await Assert.ThrowsAsync<PortalException>(() => accounts.CompleteSetupAsync("other", Password, code, Ct))).Message, StringComparison.Ordinal);
        await accounts.CompleteSetupAsync(token, Password, code, Ct);

        // The link is used up, and the code of the set-up does not sign in.
        Assert.Null(await accounts.GetSetupAsync(token, Ct));
        Assert.Equal(AdminSignIn.Failed, (await accounts.SignInAsync(Email, Password, code, Ct)).Result);
        portal.Clock.Advance(TimeSpan.FromMinutes(1));
        var (result, session) = await accounts.SignInAsync(" ADMIN@example.org", Password, WebFixture.Totp(setup.Key, portal.Clock.GetUtcNow()), Ct);
        Assert.Equal(AdminSignIn.Succeeded, result);
        Assert.Equal(Email, session!.Email);
        Assert.Equal(session, await accounts.FindSessionAsync(session.Id, session.Stamp, Ct));
        await accounts.RequireAsync(session.Id, Ct);
        // A code works once.
        Assert.Equal(AdminSignIn.Failed, (await accounts.SignInAsync(Email, Password, WebFixture.Totp(setup.Key, portal.Clock.GetUtcNow()), Ct)).Result);

        // A set-up account is not mailed at the next start.
        await accounts.EnsureAsync(Ct);
        Assert.Single(portal.Mail.Sent);
        await using var db = portal.Portal.Unscoped();
        var stored = await db.Administrators.SingleAsync(Ct);
        Assert.DoesNotContain(Password, stored.PasswordHash, StringComparison.Ordinal);
        Assert.Equal(portal.Clock.GetUtcNow(), stored.LastSignInAt);
    }

    [Fact]
    public async Task Signing_in_needs_all_three_and_locks_after_five_wrong_attempts()
    {
        await using var portal = await PortalAsync();
        var accounts = portal.Get<AdministratorAccounts>();
        var session = await SetUpAsync(portal);
        string key;
        await using (var db = portal.Portal.Unscoped())
        {
            key = Totp.Base32(portal.Get<KeyRing>().UnprotectPortalSecret((await db.Administrators.SingleAsync(Ct)).TotpSecretProtected));
        }

        string Code() => WebFixture.Totp(key, portal.Clock.GetUtcNow());
        Assert.Equal(AdminSignIn.Failed, (await accounts.SignInAsync("other@example.org", Password, Code(), Ct)).Result);
        Assert.Equal(AdminSignIn.Failed, (await accounts.SignInAsync(null, null, null, Ct)).Result);
        // Four wrong ones, then a right one: the count starts again.
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(AdminSignIn.Failed, (await accounts.SignInAsync(Email, "wrong password", Code(), Ct)).Result);
            Assert.Equal(AdminSignIn.Failed, (await accounts.SignInAsync(Email, Password, "000000", Ct)).Result);
        }

        Assert.Equal(AdminSignIn.Succeeded, (await accounts.SignInAsync(Email, Password, Code(), Ct)).Result);
        portal.Clock.Advance(TimeSpan.FromMinutes(1));
        for (var i = 0; i < AdministratorAccounts.MaxFailedAttempts - 1; i++)
        {
            Assert.Equal(AdminSignIn.Failed, (await accounts.SignInAsync(Email, "wrong password", null, Ct)).Result);
        }

        Assert.Equal(AdminSignIn.LockedOut, (await accounts.SignInAsync(Email, "wrong password", Code(), Ct)).Result);
        // Locked: the right password and code do not help, and a session that was open stays open.
        Assert.Equal(AdminSignIn.LockedOut, (await accounts.SignInAsync(Email, Password, Code(), Ct)).Result);
        Assert.NotNull(await accounts.FindSessionAsync(session.Id, session.Stamp, Ct));
        portal.Clock.Advance(AdministratorAccounts.LockoutTime + TimeSpan.FromSeconds(1));
        Assert.Equal(AdminSignIn.Succeeded, (await accounts.SignInAsync(Email, Password, Code(), Ct)).Result);
    }

    [Fact]
    public async Task Signing_out_ends_every_session()
    {
        await using var portal = await PortalAsync();
        var accounts = portal.Get<AdministratorAccounts>();
        var session = await SetUpAsync(portal);
        Assert.Null(await accounts.FindSessionAsync(session.Id, "another stamp", Ct));
        Assert.Null(await accounts.FindSessionAsync(session.Id, null, Ct));
        Assert.Null(await accounts.FindSessionAsync(Guid.NewGuid(), session.Stamp, Ct));
        await accounts.SignOutAsync(session.Id, Ct);
        Assert.Null(await accounts.FindSessionAsync(session.Id, session.Stamp, Ct));
        // The account itself is still the administrator's.
        await accounts.RequireAsync(session.Id, Ct);
    }

    [Fact]
    public async Task The_set_up_link_is_also_the_way_back_in_and_is_mailed_sparingly()
    {
        await using var portal = await PortalAsync(publicUrl: string.Empty);
        var accounts = portal.Get<AdministratorAccounts>();
        // The portal does not know its own address: the account is made, the link is asked for on the sign-in page.
        await accounts.EnsureAsync(Ct);
        Assert.Empty(portal.Mail.Sent);
        await accounts.RequestSetupLinkAsync("someone@example.org", Base, "en", Ct);
        await accounts.RequestSetupLinkAsync(null, Base, "en", Ct);
        Assert.Empty(portal.Mail.Sent);
        await accounts.RequestSetupLinkAsync("ADMIN@example.org ", Base, "nl", Ct);
        var first = Assert.Single(portal.Mail.Sent);
        Assert.Equal(PortalText.T("nl", "Set up the administrator account of Cantibeam Portal"), first.Subject);
        Assert.StartsWith("https://portal.test/admin/setup?token=", first.Link!.AbsoluteUri, StringComparison.Ordinal);
        // Asking again at once sends nothing; after the pause a new link replaces the old one.
        await accounts.RequestSetupLinkAsync(Email, Base, "en", Ct);
        Assert.Single(portal.Mail.Sent);
        var oldToken = SetupToken(portal.Mail);
        portal.Clock.Advance(AdministratorAccounts.LinkPause + TimeSpan.FromSeconds(1));
        await accounts.RequestSetupLinkAsync(Email, Base, "en", Ct);
        Assert.Equal(2, portal.Mail.Sent.Count);
        Assert.Null(await accounts.GetSetupAsync(oldToken, Ct));
        Assert.NotNull(await accounts.GetSetupAsync(SetupToken(portal.Mail), Ct));

        // The address gets no more account mails in a day than any other address.
        portal.Clock.Advance(AdministratorAccounts.LinkPause + TimeSpan.FromSeconds(1));
        await accounts.RequestSetupLinkAsync(Email, Base, "en", Ct);
        Assert.Equal(3, portal.Mail.Sent.Count);
        portal.Clock.Advance(AdministratorAccounts.LinkPause + TimeSpan.FromSeconds(1));
        await accounts.RequestSetupLinkAsync(Email, Base, "en", Ct);
        Assert.Equal(MailThrottle.MailsPerAddressPerDay, portal.Mail.Sent.Count);

        // A link works for one day.
        Assert.NotNull(await accounts.GetSetupAsync(SetupToken(portal.Mail), Ct));
        portal.Clock.Advance(Administrator.SetupLinkLifetime);
        Assert.Null(await accounts.GetSetupAsync(SetupToken(portal.Mail), Ct));
    }

    [Fact]
    public async Task A_new_set_up_replaces_the_password_and_the_app_and_ends_the_sessions()
    {
        await using var portal = await PortalAsync();
        var accounts = portal.Get<AdministratorAccounts>();
        var session = await SetUpAsync(portal);
        portal.Clock.Advance(TimeSpan.FromHours(1));
        await accounts.RequestSetupLinkAsync(Email, Base, "en", Ct);
        var token = SetupToken(portal.Mail);
        // Asking for a link changes nothing by itself: whoever asked may not be the administrator.
        Assert.NotNull(await accounts.FindSessionAsync(session.Id, session.Stamp, Ct));
        var setup = await accounts.GetSetupAsync(token, Ct);
        await accounts.CompleteSetupAsync(token, "the second long password", WebFixture.Totp(setup!.Key, portal.Clock.GetUtcNow()), Ct);
        Assert.Null(await accounts.FindSessionAsync(session.Id, session.Stamp, Ct));
        portal.Clock.Advance(TimeSpan.FromMinutes(1));
        var code = WebFixture.Totp(setup.Key, portal.Clock.GetUtcNow());
        Assert.Equal(AdminSignIn.Failed, (await accounts.SignInAsync(Email, Password, code, Ct)).Result);
        Assert.Equal(AdminSignIn.Succeeded, (await accounts.SignInAsync(Email, "the second long password", code, Ct)).Result);
    }

    [Fact]
    public async Task Another_address_in_the_settings_puts_the_old_administrator_out()
    {
        await using var portal = await PortalAsync();
        var accounts = portal.Get<AdministratorAccounts>();
        var old = new Administrator { Email = "old@example.org", SetupCompletedAt = portal.Clock.GetUtcNow(), SessionStamp = "stamp", PasswordHash = "x" };
        await using (var db = portal.Portal.Unscoped())
        {
            db.Administrators.Add(old);
            await db.SaveChangesAsync(Ct);
        }

        // Out at once, even before the account is removed.
        Assert.Null(await accounts.FindSessionAsync(old.Id, "stamp", Ct));
        await Assert.ThrowsAsync<PortalException>(() => accounts.RequireAsync(old.Id, Ct));
        Assert.Equal(AdminSignIn.Failed, (await accounts.SignInAsync("old@example.org", "x", "123456", Ct)).Result);
        await accounts.EnsureAsync(Ct);
        await using var after = portal.Portal.Unscoped();
        Assert.Equal(Email, (await after.Administrators.SingleAsync(Ct)).Email);
    }

    [Fact]
    public async Task The_link_points_at_the_administration_host_and_a_failing_mail_server_breaks_nothing()
    {
        await using var portal = await PortalAsync(adminHost: "admin.portal.test");
        var accounts = portal.Get<AdministratorAccounts>();
        portal.Mail.Failure = new System.Net.Sockets.SocketException();
        await accounts.EnsureAsync(Ct);
        Assert.Empty(portal.Mail.Sent);
        portal.Mail.Failure = null;
        portal.Clock.Advance(AdministratorAccounts.LinkPause + TimeSpan.FromSeconds(1));
        await accounts.RequestSetupLinkAsync(Email, Base, "en", Ct);
        Assert.StartsWith("https://admin.portal.test/admin/setup?token=", Assert.Single(portal.Mail.Sent).Link!.AbsoluteUri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_authenticator_secret_is_stored_encrypted()
    {
        await using var portal = await PortalAsync();
        var keys = portal.Get<KeyRing>();
        var secret = Encoding.ASCII.GetBytes("12345678901234567890");
        var stored = keys.ProtectPortalSecret(secret);
        Assert.Equal(secret, keys.UnprotectPortalSecret(stored));
        Assert.NotEqual(stored, keys.ProtectPortalSecret(secret));
        Assert.Equal(-1, stored.AsSpan().IndexOf(secret));
        Assert.Equal(keys.Derive("a", "b", 20), keys.Derive("a", "b", 20));
        Assert.NotEqual(keys.Derive("a", "b", 20), keys.Derive("a", "c", 20));
        Assert.NotEqual(keys.Derive("a", "b", 20), keys.Derive("x", "b", 20));
    }
}
