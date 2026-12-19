using System.Net;
using System.Text.RegularExpressions;
using Cantibeam.Portal.Api;
using Cantibeam.Portal.Data.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace Cantibeam.Portal.Tests;

public sealed partial class WebAccountTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Pages_need_a_sign_in_and_carry_security_headers()
    {
        await using var web = await WebFixture.CreateAsync();
        using var response = await web.Client.GetAsync(new Uri("/schedules", UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/account/login", response.Headers.Location!.PathAndQuery, StringComparison.Ordinal);
        // A CDN must not keep the redirect and send signed-in users to the sign-in page with it.
        Assert.True(response.Headers.CacheControl!.NoStore);
        Assert.True(response.Headers.CacheControl.Private);

        using var login = await web.Client.GetAsync(new Uri("/account/login", UriKind.Relative), Ct);
        Assert.Contains("frame-ancestors 'none'", login.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        Assert.Contains("connect-src 'self';", login.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        Assert.Equal("nosniff", login.Headers.GetValues("X-Content-Type-Options").Single());
        var html = await login.Content.ReadAsStringAsync(Ct);
        Assert.Contains("<html lang=\"en\"", html, StringComparison.Ordinal);
        Assert.Contains("class=\"skip\" href=\"#main\"", html, StringComparison.Ordinal);
        Assert.Contains("<label for=\"email\">", html, StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.OK, (await web.GetAsync("/health")).Status);
        var (missing, notFound) = await web.GetAsync("/no-such-page");
        Assert.Equal(HttpStatusCode.NotFound, missing);
        Assert.Contains("Page not found", notFound, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Visitors_choose_their_language()
    {
        await using var web = await WebFixture.CreateAsync();
        using var response = await web.Client.GetAsync(new Uri("/language/nl?returnUrl=/account/login", UriKind.Relative), Ct);
        Assert.Equal("/account/login", response.Headers.Location!.OriginalString);
        Assert.Contains("<html lang=\"nl\"", (await web.GetAsync("/account/login")).Html, StringComparison.Ordinal);

        // Unknown languages are ignored and foreign return addresses refused.
        using var evil = await web.Client.GetAsync(new Uri("/language/xx?returnUrl=https://evil.example/", UriKind.Relative), Ct);
        Assert.Equal("/", evil.Headers.Location!.OriginalString);
    }

    [Theory]
    [InlineData("/schedules", "/schedules")]
    [InlineData("/", "/")]
    [InlineData("//evil.example", "/")]
    [InlineData("/\\evil.example", "/")]
    [InlineData("https://evil.example", "/")]
    [InlineData("/a\nb", "/")]
    [InlineData("", "/")]
    [InlineData(null, "/")]
    public void Return_addresses_stay_on_the_portal(string? returnUrl, string expected) => Assert.Equal(expected, AccountEndpoints.SafeReturnUrl(returnUrl));

    [Fact]
    public async Task An_owner_registers_signs_out_and_signs_in_again()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        var (status, home) = await web.GetAsync("/?welcome=true");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("Welcome, Olivia Owner", home, StringComparison.Ordinal);
        // Profile, security and signing out sit in the account menu, closed by default.
        Assert.Contains("<details class=\"user-menu\">", home, StringComparison.Ordinal);
        Assert.Contains("Signed in as olivia@example.org", home, StringComparison.Ordinal);
        Assert.Contains("js/portal", home, StringComparison.Ordinal);

        var token = TokenPattern().Match((await web.GetAsync("/")).Html).Groups[1].Value;
        using (var content = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = WebUtility.HtmlDecode(token) }))
        using (var logout = await web.Client.PostAsync(new Uri("/account/logout", UriKind.Relative), content, Ct))
        {
            Assert.Equal(HttpStatusCode.Redirect, logout.StatusCode);
        }

        Assert.Equal(HttpStatusCode.Redirect, (await web.GetAsync("/")).Status);

        using (var wrong = await web.SignInAsync("olivia@example.org", "wrong password!"))
        {
            Assert.Equal(HttpStatusCode.OK, wrong.StatusCode);
            Assert.Contains("The e-mail address or password is not right.", await wrong.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        using (var right = await web.SignInAsync("olivia@example.org", WebFixture.Password))
        {
            Assert.Equal(HttpStatusCode.Redirect, right.StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, (await web.GetAsync("/")).Status);

        // A logout without the anti-forgery token is refused.
        using var forged = await web.Client.PostAsync(new Uri("/account/logout", UriKind.Relative), new FormUrlEncodedContent([]), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
    }

    [Fact]
    public async Task The_privacy_statement_is_open_to_everyone_and_linked_from_the_account_pages()
    {
        await using (var web = await WebFixture.CreateAsync())
        {
            var (status, html) = await web.GetAsync("/privacy");
            Assert.Equal(HttpStatusCode.OK, status);
            Assert.Contains("Your data is yours", html, StringComparison.Ordinal);
            Assert.Contains("AES-256-GCM", html, StringComparison.Ordinal);
            // Without settings, no operator and no contact are named.
            Assert.DoesNotContain("This portal is run by", html, StringComparison.Ordinal);
            Assert.DoesNotContain("mailto:", html, StringComparison.Ordinal);
            foreach (var page in new[] { "/account/login", "/account/register" })
            {
                Assert.Contains("href=\"/privacy\"", (await web.GetAsync(page)).Html, StringComparison.Ordinal);
            }
        }

        await using (var named = await WebFixture.CreateAsync(settings: new Dictionary<string, string?>
        {
            ["Portal:Operator"] = "St. Example Church",
            ["Portal:PrivacyContact"] = "privacy@example.org",
        }))
        {
            var html = (await named.GetAsync("/privacy")).Html;
            Assert.Contains("This portal is run by St. Example Church.", html, StringComparison.Ordinal);
            Assert.Contains("href=\"mailto:privacy@example.org\"", html, StringComparison.Ordinal);
        }

        // Something that is not an e-mail address never becomes a link.
        await using var broken = await WebFixture.CreateAsync(settings: new Dictionary<string, string?> { ["Portal:PrivacyContact"] = "javascript:alert(1)" });
        Assert.DoesNotContain("mailto:", (await broken.GetAsync("/privacy")).Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_new_owner_confirms_the_address_before_signing_in()
    {
        await using var web = await WebFixture.CreateAsync();
        var page = await web.RegisterUnconfirmedAsync();
        Assert.Contains("We sent an e-mail to olivia@example.org.", page, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await web.GetAsync("/")).Status);

        // The hint about confirming needs the right password; a wrong one gets the usual answer.
        using (var wrong = await web.SignInAsync("olivia@example.org", "wrong password!"))
        {
            var html = await wrong.Content.ReadAsStringAsync(Ct);
            Assert.Contains("The e-mail address or password is not right.", html, StringComparison.Ordinal);
            Assert.DoesNotContain("Confirm your e-mail address first", html, StringComparison.Ordinal);
        }

        using (var right = await web.SignInAsync("olivia@example.org", WebFixture.Password))
        {
            Assert.Equal(HttpStatusCode.OK, right.StatusCode);
            Assert.Contains("Confirm your e-mail address first", await right.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        // Asking for a new link gives the same answer for any address.
        foreach (var address in new[] { "olivia@example.org", "nobody@example.org" })
        {
            using var resend = await web.PostFormAsync("/account/resend-confirmation", "resend", new Dictionary<string, string> { ["Input.Email"] = address });
            Assert.Contains("If this address belongs to an account that is not confirmed yet", await resend.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        Assert.Equal(2, web.Mail.Sent.Count);
        Assert.Contains("Send a new link", (await web.GetAsync("/account/confirm-email?user=x&code=y")).Html, StringComparison.Ordinal);
        Assert.Contains("Send the link", (await web.GetAsync("/account/resend-confirmation")).Html, StringComparison.Ordinal);

        var confirmed = (await web.GetAsync(web.ConfirmationLink("olivia@example.org"))).Html;
        Assert.Contains("Your e-mail address is confirmed", confirmed, StringComparison.Ordinal);
        Assert.Contains("returnUrl=%2F%3Fwelcome%3Dtrue", confirmed, StringComparison.Ordinal);
        using var signIn = await web.SignInAsync("olivia@example.org", WebFixture.Password);
        Assert.Equal(HttpStatusCode.Redirect, signIn.StatusCode);
    }

    [Fact]
    public async Task A_password_reset_also_confirms_the_address()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterUnconfirmedAsync();
        (await web.PostFormAsync("/account/forgot-password", "forgot", new Dictionary<string, string> { ["Input.Email"] = "olivia@example.org" })).Dispose();
        var reset = web.Mail.Sent[^1].Link!.PathAndQuery;
        using (var saved = await web.PostFormAsync(reset, "reset", new Dictionary<string, string> { ["Input.Password"] = "a brand new passphrase" }))
        {
            Assert.Contains("Your password was changed.", await saved.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        using var signIn = await web.SignInAsync("olivia@example.org", "a brand new passphrase");
        Assert.Equal(HttpStatusCode.Redirect, signIn.StatusCode);
    }

    [Fact]
    public async Task Registration_problems_are_shown_and_registration_can_be_closed()
    {
        await using (var web = await WebFixture.CreateAsync())
        {
            using var weak = await web.PostFormAsync("/account/register", "register", new Dictionary<string, string>
            {
                ["Input.Organisation"] = "St. Example",
                ["Input.Name"] = "Olivia",
                ["Input.Email"] = "olivia@example.org",
                ["Input.Password"] = "short",
            });
            Assert.Contains("at least 10 characters", await weak.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

            using var nameless = await web.PostFormAsync("/account/register", "register", new Dictionary<string, string> { ["Input.Password"] = WebFixture.Password });
            Assert.Contains("alert-error", await nameless.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        await using var closed = await WebFixture.CreateAsync(registration: false);
        Assert.Contains("Registration is closed", (await closed.GetAsync("/account/register")).Html, StringComparison.Ordinal);
        Assert.DoesNotContain("/account/register", (await closed.GetAsync("/account/login")).Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Looking_at_the_security_page_does_not_sign_anyone_out()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        async Task<string?> StampAsync()
        {
            await using var scope = web.Services.CreateAsyncScope();
            return (await scope.ServiceProvider.GetRequiredService<UserManager<PortalUser>>().FindByEmailAsync("olivia@example.org"))!.SecurityStamp;
        }

        // A changed security stamp ends every session within a minute.
        var before = await StampAsync();
        var first = KeyPattern().Match((await web.GetAsync("/account/security")).Html).Groups[1].Value;
        Assert.NotEmpty(first);
        Assert.Equal(before, await StampAsync());

        // The key is kept, so a code from an app that scanned it still fits.
        Assert.Equal(first, KeyPattern().Match((await web.GetAsync("/account/security")).Html).Groups[1].Value);
    }

    [Fact]
    public async Task Two_step_verification_with_an_authenticator_and_recovery_codes()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        var security = (await web.GetAsync("/account/security")).Html;
        Assert.Contains("data:image/png;base64,", security, StringComparison.Ordinal);
        var key = KeyPattern().Match(security).Groups[1].Value.Replace(" ", string.Empty, StringComparison.Ordinal);
        Assert.NotEmpty(key);

        using (var wrong = await web.PostFormAsync("/account/security", "enable-2fa", new Dictionary<string, string> { ["EnableForm.Code"] = "000000" }))
        {
            Assert.Contains("This code is not right", await wrong.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        string page;
        using (var enable = await web.PostFormAsync("/account/security", "enable-2fa", new Dictionary<string, string> { ["EnableForm.Code"] = WebFixture.Totp(key) }))
        {
            page = await enable.Content.ReadAsStringAsync(Ct);
        }

        Assert.Contains("Save these recovery codes now.", page, StringComparison.Ordinal);
        var codes = CodePattern().Matches(page).Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(10, codes.Count);
        Assert.Contains("Recovery codes left: 10", (await web.GetAsync("/account/security")).Html, StringComparison.Ordinal);

        // A new browser: the password is not enough any more.
        var browser = web.NewBrowser();
        Assert.Equal(HttpStatusCode.Redirect, (await web.GetAsync("/account/login-2fa", browser)).Status);
        using (var first = await web.SignInAsync("olivia@example.org", WebFixture.Password, browser))
        {
            Assert.Contains("/account/login-2fa", first.Headers.Location!.OriginalString, StringComparison.Ordinal);
        }

        using (var bad = await web.PostFormAsync("/account/login-2fa", "login-2fa", new Dictionary<string, string> { ["Input.Code"] = "123 456" }, browser))
        {
            Assert.Contains("This code is not right", await bad.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        using (var good = await web.PostFormAsync("/account/login-2fa", "login-2fa", new Dictionary<string, string> { ["Input.Code"] = WebFixture.Totp(key) }, browser))
        {
            Assert.Equal(HttpStatusCode.Redirect, good.StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, (await web.GetAsync("/", browser)).Status);

        // A third browser signs in with a recovery code, once.
        var third = web.NewBrowser();
        (await web.SignInAsync("olivia@example.org", WebFixture.Password, third)).Dispose();
        using (var badCode = await web.PostFormAsync("/account/login-recovery", "login-recovery", new Dictionary<string, string> { ["Input.Code"] = "nope" }, third))
        {
            Assert.Contains("not right or was used already", await badCode.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        using (var recovered = await web.PostFormAsync("/account/login-recovery", "login-recovery", new Dictionary<string, string> { ["Input.Code"] = codes[0] }, third))
        {
            Assert.Equal(HttpStatusCode.Redirect, recovered.StatusCode);
        }

        // New codes, then turning it off needs the password.
        using (var renewed = await web.PostFormAsync("/account/security", "new-codes", new Dictionary<string, string>()))
        {
            Assert.Contains("the old ones no longer work", await renewed.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        using (var refused = await web.PostFormAsync("/account/security", "disable-2fa", new Dictionary<string, string> { ["Confirm.Password"] = "wrong" }))
        {
            Assert.Contains("The password is not right.", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        using (var off = await web.PostFormAsync("/account/security", "disable-2fa", new Dictionary<string, string> { ["Confirm.Password"] = WebFixture.Password }))
        {
            Assert.Contains("Two-step verification is off.", await off.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Changing_the_password()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        using (var wrong = await web.PostFormAsync("/account/security", "password", new Dictionary<string, string> { ["PasswordForm.Current"] = "nope", ["PasswordForm.New"] = "a brand new password" }))
        {
            Assert.Contains("alert-error", await wrong.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        using (var changed = await web.PostFormAsync("/account/security", "password", new Dictionary<string, string> { ["PasswordForm.Current"] = WebFixture.Password, ["PasswordForm.New"] = "a brand new password" }))
        {
            Assert.Contains("Your password was changed.", await changed.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        using var signIn = await web.SignInAsync("olivia@example.org", "a brand new password", web.NewBrowser());
        Assert.Equal(HttpStatusCode.Redirect, signIn.StatusCode);
    }

    [Fact]
    public async Task A_forgotten_password_is_reset_by_mail()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        web.Mail.Sent.Clear(); // the confirmation mail of the registration
        var browser = web.NewBrowser();

        using (var unknown = await web.PostFormAsync("/account/forgot-password", "forgot", new Dictionary<string, string> { ["Input.Email"] = "nobody@example.org" }, browser))
        {
            Assert.Contains("If there is an account", await unknown.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        Assert.Empty(web.Mail.Sent);
        (await web.PostFormAsync("/account/forgot-password", "forgot", new Dictionary<string, string> { ["Input.Email"] = "olivia@example.org" }, browser)).Dispose();
        var link = Assert.Single(web.Mail.Sent).Link!;
        var path = link.PathAndQuery;

        using (var broken = await web.PostFormAsync("/account/reset-password?email=olivia@example.org&code=!!", "reset", new Dictionary<string, string> { ["Input.Password"] = "another fine password" }, browser))
        {
            Assert.Contains("no longer valid", await broken.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        using (var weak = await web.PostFormAsync(path, "reset", new Dictionary<string, string> { ["Input.Password"] = "short" }, browser))
        {
            Assert.Contains("at least 10 characters", await weak.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        using (var reset = await web.PostFormAsync(path, "reset", new Dictionary<string, string> { ["Input.Password"] = "another fine password" }, browser))
        {
            Assert.Contains("Your password was changed.", await reset.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        using var signIn = await web.SignInAsync("olivia@example.org", "another fine password", browser);
        Assert.Equal(HttpStatusCode.Redirect, signIn.StatusCode);

        // The confirmation and the first reset mail count too: one more today, then the same answer but no mail.
        (await web.PostFormAsync("/account/forgot-password", "forgot", new Dictionary<string, string> { ["Input.Email"] = "olivia@example.org" }, browser)).Dispose();
        using (var many = await web.PostFormAsync("/account/forgot-password", "forgot", new Dictionary<string, string> { ["Input.Email"] = "olivia@example.org" }, browser))
        {
            Assert.Contains("If there is an account", await many.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        Assert.Equal(2, web.Mail.Sent.Count);
    }

    [Fact]
    public async Task An_invited_member_joins()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        await using (var scope = web.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<Data.Entities.PortalUser>>();
            var owner = await users.FindByEmailAsync("olivia@example.org");
            await scope.ServiceProvider.GetRequiredService<Services.Organisations.MemberService>()
                .InviteAsync(owner!.Id, "mark@example.org", token => new Uri("http://localhost/account/invitation?token=" + token), Ct);
        }

        var path = web.Mail.Sent[^1].Link!.PathAndQuery;
        var browser = web.NewBrowser();
        Assert.Contains("You are invited to join St. Example", (await web.GetAsync(path, browser)).Html, StringComparison.Ordinal);
        Assert.Contains("no longer valid", (await web.GetAsync("/account/invitation?token=nope", browser)).Html, StringComparison.Ordinal);

        using (var weak = await web.PostFormAsync(path, "invitation", new Dictionary<string, string> { ["Input.Name"] = "Mark", ["Input.Password"] = "short" }, browser))
        {
            Assert.Contains("at least 10 characters", await weak.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        using (var joined = await web.PostFormAsync(path, "invitation", new Dictionary<string, string> { ["Input.Name"] = "Mark Member", ["Input.Password"] = "another good password" }, browser))
        {
            Assert.Equal(HttpStatusCode.Redirect, joined.StatusCode);
        }

        Assert.Contains("Welcome, Mark Member", (await web.GetAsync("/", browser)).Html, StringComparison.Ordinal);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\" (?:type=\"hidden\" )?value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    [GeneratedRegex("<code aria-label=\"[^\"]*\">([a-z0-9 ]+)</code>")]
    private static partial Regex KeyPattern();

    [GeneratedRegex("<li>([A-Z0-9-]{8,})</li>")]
    private static partial Regex CodePattern();
}
