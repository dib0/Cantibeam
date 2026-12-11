using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Mail;
using Microsoft.Extensions.Time.Testing;

namespace Cantibeam.Portal.Tests;

public sealed class MailThrottleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Each_address_gets_a_few_mails_a_day()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        var throttle = new MailThrottle(clock, Microsoft.Extensions.Options.Options.Create(new PortalOptions()));
        for (var i = 0; i < MailThrottle.MailsPerAddressPerDay; i++)
        {
            Assert.True(throttle.TryMail("a@example.org"));
        }

        Assert.False(throttle.TryMail(" A@Example.org "));
        Assert.True(throttle.TryMail("b@example.org"));
        clock.Advance(TimeSpan.FromHours(24));
        Assert.True(throttle.TryMail("a@example.org"));
        Assert.Throws<ArgumentException>(() => throttle.TryMail(" "));
    }

    [Fact]
    public void Addresses_without_recent_mail_are_forgotten_when_many_are_tracked()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        var throttle = new MailThrottle(clock, Microsoft.Extensions.Options.Options.Create(new PortalOptions()));
        for (var i = 0; i <= 10_001; i++)
        {
            throttle.TryMail($"p{i}@example.org");
        }

        clock.Advance(TimeSpan.FromDays(2));
        Assert.True(throttle.TryMail("new@example.org"));
        Assert.True(throttle.TryMail("p1@example.org"));
    }

    [Fact]
    public async Task Registrations_are_capped_per_hour_and_mails_per_address()
    {
        await using var portal = await PortalFixture.CreateAsync(s => s["Portal:MaxRegistrationsPerHour"] = "2");
        var owner = await portal.RegisterAsync(email: "one@example.org");
        await portal.RegisterAsync(email: "two@example.org");
        var refused = await Assert.ThrowsAsync<PortalException>(() => portal.Organisations.RegisterAsync("three@example.org", "Three", "a good long password", "Third", "en", Ct));
        Assert.Equal("Many organisations registered in the last hour. Please try again later.", refused.Message);
        portal.Clock.Advance(TimeSpan.FromHours(1));
        await portal.RegisterAsync(email: "three@example.org");

        for (var i = 0; i < MailThrottle.MailsPerAddressPerDay; i++)
        {
            await portal.Members.InviteAsync(owner.Id, "guest@example.org", t => new Uri("https://p/" + t), Ct);
        }

        var many = await Assert.ThrowsAsync<PortalException>(() => portal.Members.InviteAsync(owner.Id, "guest@example.org", t => new Uri("https://p/" + t), Ct));
        Assert.Contains("several e-mails", many.Message, StringComparison.Ordinal);
        Assert.Equal(MailThrottle.MailsPerAddressPerDay, portal.Mail.Sent.Count(m => m.To == "guest@example.org"));
    }
}
