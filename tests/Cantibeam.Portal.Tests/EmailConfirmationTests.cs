using System.Net.Sockets;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Mail;
using Cantibeam.Portal.Services.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Cantibeam.Portal.Tests;

/// <summary>New accounts confirm their e-mail address before they can sign in.</summary>
public sealed class EmailConfirmationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Uri Link(Guid user, string code) => new($"https://portal.test/account/confirm-email?user={user}&code={code}");

    private static (string User, string Code) Parts(MailMessage message)
    {
        var query = System.Web.HttpUtility.ParseQueryString(message.Link!.Query);
        return (query["user"]!, query["code"]!);
    }

    [Fact]
    public async Task The_mailed_link_confirms_the_address_once_and_for_all()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync(language: "nl", confirm: false);
        Assert.False(owner.EmailConfirmed);

        Assert.True(await portal.Confirmation.SendAsync(owner, Link, Ct));
        var mail = Assert.Single(portal.Mail.Sent);
        Assert.Equal("owner@example.org", mail.To);
        Assert.Equal("Bevestig je e-mailadres voor Cantibeam Portal", mail.Subject);
        var (user, code) = Parts(mail);

        Assert.False(await portal.Confirmation.ConfirmAsync(user, code + "x"));
        Assert.True(await portal.Confirmation.ConfirmAsync(user, code));
        Assert.True((await portal.Get<UserManager<Cantibeam.Portal.Data.Entities.PortalUser>>().FindByIdAsync(user))!.EmailConfirmed);
        // A second click is fine, and a confirmed account gets no new mails.
        Assert.True(await portal.Confirmation.ConfirmAsync(user, code));
        Assert.False(await portal.Confirmation.SendAsync(owner, Link, Ct));
        await portal.Confirmation.ResendAsync("owner@example.org", Link, Ct);
        Assert.Single(portal.Mail.Sent);
    }

    [Theory]
    [InlineData(null, "abc")]
    [InlineData("not-a-guid", "abc")]
    [InlineData("00000000-0000-0000-0000-000000000001", null)]
    [InlineData("00000000-0000-0000-0000-000000000001", "!!not base64!!")]
    [InlineData("00000000-0000-0000-0000-000000000001", "YWJj")]
    public async Task Broken_links_confirm_nothing(string? user, string? code)
    {
        await using var portal = await PortalFixture.CreateAsync();
        Assert.False(await portal.Confirmation.ConfirmAsync(user, code));
        Assert.False(await portal.Confirmation.ConfirmAsync(Guid.NewGuid().ToString(), new string('a', 5000)));
    }

    [Fact]
    public async Task Resending_only_mails_unconfirmed_accounts_and_survives_a_mail_failure()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync(confirm: false);
        await portal.Confirmation.ResendAsync("nobody@example.org", Link, Ct);
        await portal.Confirmation.ResendAsync("  ", Link, Ct);
        await portal.Confirmation.ResendAsync(null, Link, Ct);
        Assert.Empty(portal.Mail.Sent);

        await portal.Confirmation.ResendAsync(" owner@example.org ", Link, Ct);
        Assert.Single(portal.Mail.Sent);

        portal.Mail.Failure = new SocketException();
        Assert.False(await portal.Confirmation.SendAsync(owner, Link, Ct));
        portal.Mail.Failure = new ArgumentException("a bug, not a delivery problem");
        await Assert.ThrowsAsync<ArgumentException>(() => portal.Confirmation.SendAsync(owner, Link, Ct));
        await Assert.ThrowsAsync<ArgumentNullException>(() => portal.Confirmation.SendAsync(null!, Link, Ct));
        await Assert.ThrowsAsync<ArgumentNullException>(() => portal.Confirmation.MarkConfirmedAsync(null!));
    }

    [Fact]
    public async Task Registrations_never_confirmed_are_removed_after_a_week()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var abandoned = await portal.RegisterAsync("gone@example.org", "Never confirmed", confirm: false);
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner);

        // An unconfirmed account in an organisation with confirmed members goes alone (not made by the portal
        // itself, but the clean-up must not take the organisation with it).
        Cantibeam.Portal.Data.Entities.PortalUser stray;
        await using (var db = portal.Portal.Unscoped())
        {
            stray = await db.Users.SingleAsync(u => u.Id == member.Id, Ct);
            stray.EmailConfirmed = false;
            await db.SaveChangesAsync(Ct);
        }

        portal.Clock.Advance(TimeSpan.FromDays(6));
        Assert.Equal(0, await portal.Confirmation.PurgeUnconfirmedAsync(Ct));

        portal.Clock.Advance(TimeSpan.FromDays(2));
        var (_, _, _, unconfirmed) = await portal.Get<RetentionJob>().RunOnceAsync(Ct);
        Assert.Equal(2, unconfirmed);
        await using (var db = portal.Portal.Unscoped())
        {
            Assert.False(await db.Users.AnyAsync(u => u.Id == abandoned.Id || u.Id == member.Id, Ct));
            Assert.False(await db.Organisations.AnyAsync(o => o.Id == abandoned.OrganisationId, Ct));
            Assert.True(await db.Organisations.AnyAsync(o => o.Id == owner.OrganisationId, Ct));
            Assert.True(await db.Users.AnyAsync(u => u.Id == owner.Id, Ct));
        }

        // The address is free again.
        await portal.RegisterAsync("gone@example.org", "Second try");
    }

    [Fact]
    public void Delivery_failures_are_told_apart_from_bugs()
    {
        Assert.True(MailSender.IsDeliveryFailure(new IOException()));
        Assert.True(MailSender.IsDeliveryFailure(new SocketException()));
        Assert.True(MailSender.IsDeliveryFailure(new MailKit.Security.AuthenticationException()));
        Assert.True(MailSender.IsDeliveryFailure(new MimeKit.ParseException("bad address", 0, 0)));
        Assert.True(MailSender.IsDeliveryFailure(new TimeoutException()));
        Assert.True(MailSender.IsDeliveryFailure(new MailKit.Security.SslHandshakeException()));
        Assert.False(MailSender.IsDeliveryFailure(new ArgumentNullException()));
    }
}
