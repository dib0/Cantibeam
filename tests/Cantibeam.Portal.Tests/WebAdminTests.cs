using System.Net;
using System.Text.RegularExpressions;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cantibeam.Portal.Tests;

/// <summary>The administration pages, used as the portal's administrator would in a browser.</summary>
public sealed partial class WebAdminTests
{
    private const string Admin = "admin@example.org";
    private const string AdminPassword = "a long admin password";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Started(WebFixture Web, ShiftedClock Clock, string Key) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Web.DisposeAsync();

        /// <summary>A code of the administrator's authenticator app that was not used before.</summary>
        public string NextCode()
        {
            Clock.Advance(TimeSpan.FromSeconds(31));
            return WebFixture.Totp(Key, Clock.GetUtcNow());
        }

        public Task<HttpResponseMessage> SignInAsync(HttpClient? client = null, string password = AdminPassword, string? code = null) =>
            Web.PostFormAsync("/admin/login", "admin-login", new Dictionary<string, string>
            {
                ["Email"] = Admin,
                ["Password"] = password,
                ["Code"] = code ?? NextCode(),
            }, client);
    }

    private static async Task<(WebFixture Web, ShiftedClock Clock)> PortalAsync(IDictionary<string, string?>? more = null)
    {
        var clock = new ShiftedClock();
        var settings = new Dictionary<string, string?> { ["Portal:AdminEmail"] = Admin, ["Portal:PublicUrl"] = "http://localhost" };
        foreach (var (key, value) in more ?? new Dictionary<string, string?>())
        {
            settings[key] = value;
        }

        return (await WebFixture.CreateAsync(settings: settings, clock: clock), clock);
    }

    private static string SetupLink(WebFixture web) => web.Mail.Sent.Last(m => m.Link?.AbsolutePath == "/admin/setup").Link!.PathAndQuery;

    /// <summary>A portal whose administrator went through the mailed set-up link and is signed in on <see cref="WebFixture.Client"/>.</summary>
    private static async Task<Started> StartAsync(IDictionary<string, string?>? more = null)
    {
        var (web, clock) = await PortalAsync(more);
        var link = SetupLink(web);
        var (status, html) = await web.GetAsync(link);
        Assert.Equal(HttpStatusCode.OK, status);
        var key = KeyPattern().Match(html).Groups[1].Value.Replace(" ", string.Empty, StringComparison.Ordinal);
        using (var done = await web.PostFormAsync(link, "admin-setup", new Dictionary<string, string>
        {
            ["Password"] = AdminPassword,
            ["Repeat"] = AdminPassword,
            ["Code"] = WebFixture.Totp(key, clock.GetUtcNow()),
        }))
        {
            Assert.Contains("The account is set up.", await done.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        var started = new Started(web, clock, key);
        using var signIn = await started.SignInAsync();
        Assert.Equal(HttpStatusCode.Redirect, signIn.StatusCode);
        Assert.EndsWith("/admin", signIn.Headers.Location!.OriginalString, StringComparison.Ordinal);
        return started;
    }

    private static async Task<string> PostAsync(WebFixture web, string path, string form, Dictionary<string, string>? fields = null)
    {
        using var response = await web.PostFormAsync(path, form, fields ?? []);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync(Ct);
    }

    private static async Task<PortalUser> UserAsync(WebFixture web, string email)
    {
        await using var db = web.Services.GetRequiredService<PortalDb>().Unscoped();
        return await db.Users.AsNoTracking().SingleAsync(u => u.Email == email, Ct);
    }

    [Fact]
    public async Task Without_an_administrator_in_the_settings_the_pages_do_not_exist()
    {
        await using var web = await WebFixture.CreateAsync();
        foreach (var path in new[] { "/admin", "/admin/login", "/admin/setup?token=x", "/admin/accounts", "/admin/addresses", $"/admin/organisations/{Guid.NewGuid()}" })
        {
            var (status, html) = await web.GetAsync(path);
            Assert.Equal(HttpStatusCode.NotFound, status);
            Assert.Contains("Page not found", html, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task The_administrator_sets_the_account_up_through_the_mailed_link()
    {
        var (web, clock) = await PortalAsync();
        await using var fixture = web;
        // Nothing opens without signing in, and nothing but the sign-in page says the pages exist.
        using (var closed = await web.Client.GetAsync(new Uri("/admin", UriKind.Relative), Ct))
        {
            Assert.Equal(HttpStatusCode.Redirect, closed.StatusCode);
            Assert.Equal("/admin/login", closed.Headers.Location!.OriginalString);
            Assert.Equal("noindex, nofollow", closed.Headers.GetValues("X-Robots-Tag").Single());
        }

        using (var content = new FormUrlEncodedContent([]))
        using (var post = await web.Client.PostAsync(new Uri("/admin/addresses", UriKind.Relative), content, Ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, post.StatusCode);
        }

        Assert.Contains("This link is no longer valid.", (await web.GetAsync("/admin/setup?token=wrong")).Html, StringComparison.Ordinal);
        Assert.Contains("This link is no longer valid.", (await web.GetAsync("/admin/setup")).Html, StringComparison.Ordinal);

        var link = SetupLink(web);
        var (_, page) = await web.GetAsync(link);
        Assert.Contains("For admin@example.org.", page, StringComparison.Ordinal);
        Assert.Contains("src=\"data:image/png;base64,", page, StringComparison.Ordinal);
        var key = KeyPattern().Match(page).Groups[1].Value.Replace(" ", string.Empty, StringComparison.Ordinal);
        Assert.Equal(32, key.Length);
        var code = WebFixture.Totp(key, clock.GetUtcNow());

        var unequal = await PostAsync(web, link, "admin-setup", new() { ["Password"] = AdminPassword, ["Repeat"] = AdminPassword + "x", ["Code"] = code });
        Assert.Contains("The two passwords are not the same.", unequal, StringComparison.Ordinal);
        var weak = await PostAsync(web, link, "admin-setup", new() { ["Password"] = "short", ["Repeat"] = "short", ["Code"] = code });
        Assert.Contains("Choose a password of at least 10 characters", weak, StringComparison.Ordinal);
        var wrongCode = await PostAsync(web, link, "admin-setup", new() { ["Password"] = AdminPassword, ["Repeat"] = AdminPassword, ["Code"] = "000000" });
        Assert.Contains("This code is not right.", wrongCode, StringComparison.Ordinal);
        // The key stays the same, so the app that was just set up keeps working.
        Assert.Contains(KeyPattern().Match(page).Groups[1].Value, wrongCode, StringComparison.Ordinal);
        var done = await PostAsync(web, link, "admin-setup", new() { ["Password"] = AdminPassword, ["Repeat"] = AdminPassword, ["Code"] = code });
        Assert.Contains("The account is set up.", done, StringComparison.Ordinal);
        Assert.Contains("This link is no longer valid.", (await web.GetAsync(link)).Html, StringComparison.Ordinal);

        var started = new Started(web, clock, key);
        using (var wrong = await started.SignInAsync(password: "not the password"))
        {
            Assert.Equal(HttpStatusCode.OK, wrong.StatusCode);
            Assert.Contains("The e-mail address, password or code is not right.", await wrong.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        using (var wrong = await started.SignInAsync(code: "123456"))
        {
            Assert.Contains("The e-mail address, password or code is not right.", await wrong.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        using (var right = await started.SignInAsync())
        {
            Assert.EndsWith("/admin", right.Headers.Location!.OriginalString, StringComparison.Ordinal);
        }

        var (status, home) = await web.GetAsync("/admin");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("Signed in as admin@example.org", home, StringComparison.Ordinal);
        Assert.Contains("0 organisations with 0 accounts", home, StringComparison.Ordinal);
        Assert.Contains("No organisations found.", home, StringComparison.Ordinal);
        // Signed in, the sign-in page leads on.
        using (var again = await web.Client.GetAsync(new Uri("/admin/login", UriKind.Relative), Ct))
        {
            Assert.EndsWith("/admin", again.Headers.Location!.OriginalString, StringComparison.Ordinal);
        }

        // Five wrong attempts lock the sign-in; the open session goes on.
        using var other = web.NewBrowser();
        for (var i = 0; i < 4; i++)
        {
            using var wrong = await started.SignInAsync(other, "not the password");
            Assert.Contains("is not right.", await wrong.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        using (var locked = await started.SignInAsync(other, "not the password"))
        {
            Assert.Contains("Too many attempts. Try again in 15 minutes.", await locked.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        using (var locked = await started.SignInAsync(other))
        {
            Assert.Contains("Too many attempts.", await locked.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        Assert.Equal(HttpStatusCode.OK, (await web.GetAsync("/admin")).Status);
    }

    [Fact]
    public async Task The_administrators_sign_in_is_apart_from_the_members()
    {
        await using var started = await StartAsync();
        var web = started.Web;
        // The administrator is nobody on the members' pages.
        using (var schedules = await web.Client.GetAsync(new Uri("/schedules", UriKind.Relative), Ct))
        {
            Assert.StartsWith("/account/login", schedules.Headers.Location!.PathAndQuery, StringComparison.Ordinal);
        }

        // A member, even an owner, is nobody on the administration pages.
        using var member = web.NewBrowser();
        await web.RegisterAsync(client: member);
        foreach (var path in new[] { "/admin", "/admin/accounts", "/admin/addresses", $"/admin/organisations/{(await UserAsync(web, "olivia@example.org")).OrganisationId}" })
        {
            using var response = await member.GetAsync(new Uri(path, UriKind.Relative), Ct);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Equal("/admin/login", response.Headers.Location!.OriginalString);
        }

        var loginPage = (await web.GetAsync("/admin/login", member)).Html;
        Assert.DoesNotContain("olivia@example.org", loginPage, StringComparison.Ordinal);
        Assert.DoesNotContain("Signed in as", loginPage, StringComparison.Ordinal);

        // An hour without a page ends the session.
        started.Clock.Advance(TimeSpan.FromMinutes(50));
        Assert.Equal(HttpStatusCode.OK, (await web.GetAsync("/admin")).Status);
        started.Clock.Advance(TimeSpan.FromMinutes(50));
        Assert.Equal(HttpStatusCode.OK, (await web.GetAsync("/admin")).Status);
        started.Clock.Advance(TimeSpan.FromMinutes(61));
        Assert.Equal(HttpStatusCode.Redirect, (await web.GetAsync("/admin")).Status);

        using (var signIn = await started.SignInAsync())
        {
            Assert.Equal(HttpStatusCode.Redirect, signIn.StatusCode);
        }

        // Signing out needs the page's own form, and ends the session in every browser.
        using var second = web.NewBrowser();
        using (var signIn = await started.SignInAsync(second))
        {
            Assert.Equal(HttpStatusCode.Redirect, signIn.StatusCode);
        }

        using (var content = new FormUrlEncodedContent([]))
        using (var forged = await web.Client.PostAsync(new Uri("/admin/logout", UriKind.Relative), content, Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, (await web.GetAsync("/admin")).Status);
        using (var content = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = await web.TokenAsync("/admin") }))
        using (var signOut = await web.Client.PostAsync(new Uri("/admin/logout", UriKind.Relative), content, Ct))
        {
            Assert.Equal("/admin/login", signOut.Headers.Location!.OriginalString);
        }

        Assert.Equal(HttpStatusCode.Redirect, (await web.GetAsync("/admin")).Status);
        Assert.Equal(HttpStatusCode.Redirect, (await web.GetAsync("/admin", second)).Status);
    }

    [Fact]
    public async Task The_administrator_manages_an_organisation()
    {
        await using var started = await StartAsync();
        var web = started.Web;
        using var member = web.NewBrowser();
        await web.RegisterAsync(client: member);
        var owner = await UserAsync(web, "olivia@example.org");
        var page = $"/admin/organisations/{owner.OrganisationId}";

        var list = (await web.GetAsync("/admin")).Html;
        Assert.Contains("1 organisations with 1 accounts; 0 blocked, 0 being deleted.", list, StringComparison.Ordinal);
        Assert.Contains($"<a href=\"{page}\">St. Example</a>", list, StringComparison.Ordinal);
        Assert.Contains("St. Example", (await web.GetAsync("/admin?q=exam")).Html, StringComparison.Ordinal);
        Assert.Contains("No organisations found.", (await web.GetAsync("/admin?q=nowhere")).Html, StringComparison.Ordinal);

        var about = (await web.GetAsync(page)).Html;
        Assert.Contains("<h1>St. Example</h1>", about, StringComparison.Ordinal);
        Assert.Contains($"<a href=\"/admin/accounts/{owner.Id}\">Olivia Owner</a>", about, StringComparison.Ordinal);
        Assert.Contains("Active", about, StringComparison.Ordinal);

        Assert.Contains("Enter a name for the organisation.", await PostAsync(web, page, "rename", new() { ["NewName"] = " " }), StringComparison.Ordinal);
        var renamed = await PostAsync(web, page, "rename", new() { ["NewName"] = "St. Sample" });
        Assert.Contains("The name is saved.", renamed, StringComparison.Ordinal);
        Assert.Contains("<h1>St. Sample</h1>", renamed, StringComparison.Ordinal);

        var blocked = await PostAsync(web, page, "block");
        Assert.Contains("The organisation is blocked.", blocked, StringComparison.Ordinal);
        Assert.Contains("Unblock the organisation", blocked, StringComparison.Ordinal);
        Assert.Contains("1 blocked", (await web.GetAsync("/admin")).Html, StringComparison.Ordinal);
        // The member is told why nothing works.
        Assert.Contains("This organisation is blocked.", (await web.GetAsync("/schedules", member)).Html, StringComparison.Ordinal);
        Assert.Contains("The organisation is no longer blocked.", await PostAsync(web, page, "unblock"), StringComparison.Ordinal);
        Assert.DoesNotContain("This organisation is blocked.", (await web.GetAsync("/schedules", member)).Html, StringComparison.Ordinal);

        Assert.Contains("Type the name of the organisation to delete it.", await PostAsync(web, page, "delete", new() { ["TypedName"] = "St. Example" }), StringComparison.Ordinal);
        var deleted = await PostAsync(web, page, "delete", new() { ["TypedName"] = "St. Sample" });
        Assert.Contains("The organisation is closed and will be deleted.", deleted, StringComparison.Ordinal);
        Assert.Contains("Cancel the deletion", deleted, StringComparison.Ordinal);
        Assert.Contains("1 being deleted", (await web.GetAsync("/admin")).Html, StringComparison.Ordinal);
        Assert.Contains("The deletion is cancelled.", await PostAsync(web, page, "restore"), StringComparison.Ordinal);

        // The activity log shows what the members did and what the administrator did.
        var (status, activity) = await web.GetAsync(page + "/activity");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("Activity log of St. Sample", activity, StringComparison.Ordinal);
        Assert.Contains("Portal administrator", activity, StringComparison.Ordinal);
        Assert.Contains("Renamed the organisation: St. Example &gt; St. Sample", activity, StringComparison.Ordinal);
        Assert.Contains("Blocked the organisation", activity, StringComparison.Ordinal);
        Assert.Contains("Olivia Owner", activity, StringComparison.Ordinal);
        // The owner reads the same on the organisation page.
        var own = (await web.GetAsync("/organisation", member)).Html;
        Assert.Contains("Portal administrator", own, StringComparison.Ordinal);
        Assert.Contains("Unblocked the organisation", own, StringComparison.Ordinal);

        // An organisation that does not exist.
        var missing = $"/admin/organisations/{Guid.NewGuid()}";
        Assert.Contains("This item no longer exists.", (await web.GetAsync(missing)).Html, StringComparison.Ordinal);
        Assert.Contains("This item no longer exists.", (await web.GetAsync(missing + "/activity")).Html, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await web.GetAsync("/admin/organisations/not-an-id")).Status);
    }

    [Fact]
    public async Task The_administrator_helps_a_member_back_into_their_account()
    {
        await using var started = await StartAsync();
        var web = started.Web;
        using var member = web.NewBrowser();
        await web.RegisterAsync(client: member);
        var owner = await UserAsync(web, "olivia@example.org");
        var page = $"/admin/accounts/{owner.Id}";

        Assert.Contains("Search for the person you want to help.", (await web.GetAsync("/admin/accounts")).Html, StringComparison.Ordinal);
        Assert.Contains("No accounts found.", (await web.GetAsync("/admin/accounts?q=nobody")).Html, StringComparison.Ordinal);
        var found = (await web.GetAsync("/admin/accounts?q=olivia%40")).Html;
        Assert.Contains($"<a href=\"{page}\">Olivia Owner</a>", found, StringComparison.Ordinal);
        Assert.Contains($"<a href=\"/admin/organisations/{owner.OrganisationId}\">St. Example</a>", found, StringComparison.Ordinal);

        var about = (await web.GetAsync(page)).Html;
        Assert.Contains("<h1>Olivia Owner</h1>", about, StringComparison.Ordinal);
        Assert.Contains("Two-step verification is off for this account.", about, StringComparison.Ordinal);
        Assert.DoesNotContain("Locked out", about, StringComparison.Ordinal);
        // No password is ever typed here.
        Assert.DoesNotContain("type=\"password\"", about, StringComparison.Ordinal);

        web.Mail.Sent.Clear();
        Assert.Contains("The link is sent.", await PostAsync(web, page, "reset"), StringComparison.Ordinal);
        var reset = Assert.Single(web.Mail.Sent);
        Assert.Equal(("olivia@example.org", "/account/reset-password"), (reset.To, reset.Link!.AbsolutePath));
        // The link opens the page where the person chooses the password, and it works.
        using (var chosen = await web.PostFormAsync(reset.Link.PathAndQuery, "reset", new Dictionary<string, string>
        {
            ["Input.Password"] = "a brand new password",
            ["Input.ConfirmPassword"] = "a brand new password",
        }, member))
        {
            Assert.Equal(HttpStatusCode.OK, chosen.StatusCode);
        }

        using var fresh = web.NewBrowser();
        using (var signIn = await web.SignInAsync("olivia@example.org", "a brand new password", fresh))
        {
            Assert.Equal(HttpStatusCode.Redirect, signIn.StatusCode);
        }

        web.Mail.Failure = new System.Net.Sockets.SocketException();
        Assert.Contains("The e-mail could not be sent.", await PostAsync(web, page, "reset"), StringComparison.Ordinal);
        web.Mail.Failure = null;

        Assert.Contains("Enter a valid e-mail address.", await PostAsync(web, page, "email", new() { ["NewEmail"] = "nonsense" }), StringComparison.Ordinal);
        var changed = await PostAsync(web, page, "email", new() { ["NewEmail"] = "olivia@new.example" });
        Assert.Contains("The e-mail address is changed.", changed, StringComparison.Ordinal);
        Assert.Contains("olivia@new.example", changed, StringComparison.Ordinal);
        Assert.Equal("olivia@example.org", web.Mail.Sent[^1].To);
        using (var signIn = await web.SignInAsync("olivia@new.example", "a brand new password", web.NewBrowser()))
        {
            Assert.Equal(HttpStatusCode.Redirect, signIn.StatusCode);
        }

        // Two-step verification on, as the member would have done, and the administrator takes it off.
        await using (var scope = web.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<PortalUser>>();
            var user = await users.FindByIdAsync(owner.Id.ToString());
            await users.ResetAuthenticatorKeyAsync(user!);
            await users.SetTwoFactorEnabledAsync(user!, true);
            await users.SetLockoutEndDateAsync(user!, started.Clock.GetUtcNow() + TimeSpan.FromMinutes(15));
        }

        var guarded = (await web.GetAsync(page)).Html;
        Assert.Contains("Turn off two-step verification", guarded, StringComparison.Ordinal);
        Assert.Contains("Locked out", guarded, StringComparison.Ordinal);
        Assert.Contains("They can sign in again.", await PostAsync(web, page, "unlock"), StringComparison.Ordinal);
        var off = await PostAsync(web, page, "twostep");
        Assert.Contains("Two-step verification is turned off.", off, StringComparison.Ordinal);
        Assert.Contains("Two-step verification is off for this account.", off, StringComparison.Ordinal);
        Assert.DoesNotContain("Locked out", off, StringComparison.Ordinal);
        Assert.Equal("Two-step verification of your Cantibeam Portal account was turned off", web.Mail.Sent[^1].Subject);
        using (var signIn = await web.SignInAsync("olivia@new.example", "a brand new password", web.NewBrowser()))
        {
            // Straight in, without a code.
            Assert.DoesNotContain("login-2fa", signIn.Headers.Location!.OriginalString, StringComparison.Ordinal);
        }

        Assert.Contains("This item no longer exists.", (await web.GetAsync($"/admin/accounts/{Guid.NewGuid()}")).Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_administrator_gets_a_list_of_addresses_to_write_to()
    {
        await using var started = await StartAsync();
        var web = started.Web;
        using var member = web.NewBrowser();
        await web.RegisterAsync(client: member);
        await web.RegisterUnconfirmedAsync("unconfirmed@example.org", web.NewBrowser());

        var before = (await web.GetAsync("/admin/addresses")).Html;
        Assert.DoesNotContain("olivia@example.org", before, StringComparison.Ordinal);
        var owners = await PostAsync(web, "/admin/addresses", "addresses", new() { ["Who"] = "owners" });
        Assert.Contains("1 addresses", owners, StringComparison.Ordinal);
        Assert.Contains(">olivia@example.org</textarea>", owners, StringComparison.Ordinal);
        Assert.DoesNotContain("unconfirmed@example.org", owners, StringComparison.Ordinal);
        Assert.Contains(">olivia@example.org</textarea>", await PostAsync(web, "/admin/addresses", "addresses", new() { ["Who"] = "all" }), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_sign_in_page_mails_a_new_set_up_link_to_the_administrator_only()
    {
        await using var started = await StartAsync();
        var web = started.Web;
        using var visitor = web.NewBrowser();
        web.Mail.Sent.Clear();
        const string answer = "we sent an e-mail with a link.";
        using (var stranger = await web.PostFormAsync("/admin/login", "admin-link", new Dictionary<string, string> { ["LinkEmail"] = "someone@example.org" }, visitor))
        {
            Assert.Contains(answer, await stranger.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        Assert.Empty(web.Mail.Sent);
        started.Clock.Advance(TimeSpan.FromHours(1));
        using (var real = await web.PostFormAsync("/admin/login", "admin-link", new Dictionary<string, string> { ["LinkEmail"] = Admin }, visitor))
        {
            Assert.Contains(answer, await real.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        var mail = Assert.Single(web.Mail.Sent);
        Assert.Equal((Admin, "/admin/setup"), (mail.To, mail.Link!.AbsolutePath));
        Assert.Equal(HttpStatusCode.OK, (await web.GetAsync(mail.Link.PathAndQuery, visitor)).Status);
    }

    [Fact]
    public async Task The_pages_answer_only_on_the_administration_host()
    {
        var (web, _) = await PortalAsync(new Dictionary<string, string?> { ["Portal:AdminHost"] = "admin.localhost" });
        await using var fixture = web;
        Assert.Equal(HttpStatusCode.NotFound, (await web.GetAsync("/admin/login")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await web.GetAsync(SetupLink(web))).Status);
        Assert.Equal("admin.localhost", web.Mail.Sent.Last(m => m.Link?.AbsolutePath == "/admin/setup").Link!.Host);
        using var onHost = await web.Client.GetAsync(new Uri("http://admin.localhost/admin/login"), Ct);
        Assert.Equal(HttpStatusCode.OK, onHost.StatusCode);
        Assert.Contains("Administrator sign-in", await onHost.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        // The rest of the portal is not touched.
        Assert.Equal(HttpStatusCode.OK, (await web.GetAsync("/account/login")).Status);
    }

    [Fact]
    public async Task Another_address_in_the_settings_ends_the_old_administrators_session()
    {
        await using var started = await StartAsync();
        Assert.Equal(HttpStatusCode.OK, (await started.Web.GetAsync("/admin")).Status);

        // The portal starts again on the same data, with another administrator in its settings.
        var (restarted, _) = await PortalAsync(new Dictionary<string, string?>
        {
            ["Portal:DataDirectory"] = started.Web.DataDirectory,
            ["Portal:AdminEmail"] = "successor@example.org",
        });
        await using var fixture = restarted;
        using var oldBrowser = restarted.NewBrowser(started.Web.Cookies);
        using (var refused = await oldBrowser.GetAsync(new Uri("/admin", UriKind.Relative), Ct))
        {
            Assert.Equal(HttpStatusCode.Redirect, refused.StatusCode);
            Assert.Equal("/admin/login", refused.Headers.Location!.OriginalString);
        }

        using (var signIn = await new Started(restarted, started.Clock, started.Key).SignInAsync(oldBrowser))
        {
            Assert.Contains("is not right.", await signIn.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        Assert.Equal("successor@example.org", restarted.Mail.Sent.Last(m => m.Link?.AbsolutePath == "/admin/setup").To);
        await using var db = restarted.Services.GetRequiredService<PortalDb>().Unscoped();
        Assert.Equal("successor@example.org", (await db.Administrators.SingleAsync(Ct)).Email);
    }

    [GeneratedRegex("<code>([A-Z2-7 ]+)</code>")]
    private static partial Regex KeyPattern();
}
