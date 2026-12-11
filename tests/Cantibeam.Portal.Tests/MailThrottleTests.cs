using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Mail;
using Microsoft.EntityFrameworkCore;

namespace Cantibeam.Portal.Tests;

public sealed class MailThrottleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Each_address_gets_a_few_mails_a_day()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var throttle = portal.Get<MailThrottle>();
        for (var i = 0; i < MailThrottle.MailsPerAddressPerDay; i++)
        {
            Assert.True(await throttle.TryMailAsync("a@example.org", Ct));
        }

        Assert.False(await throttle.TryMailAsync(" A@Example.org ", Ct));
        Assert.True(await throttle.TryMailAsync("b@example.org", Ct));
        portal.Clock.Advance(TimeSpan.FromHours(24));
        Assert.True(await throttle.TryMailAsync("a@example.org", Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => throttle.TryMailAsync(" ", Ct));
    }

    [Fact]
    public async Task The_limits_hold_across_instances_and_store_no_addresses()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var options = Microsoft.Extensions.Options.Options.Create(new PortalOptions { MaxRegistrationsPerHour = 1 });

        // Two instances of the portal on one database share the counts.
        var first = new MailThrottle(portal.Portal, portal.Clock, options);
        var second = new MailThrottle(portal.Portal, portal.Clock, options);
        Assert.True(await first.TryMailAsync("shared@example.org", Ct));
        Assert.True(await second.TryMailAsync("shared@example.org", Ct));
        Assert.True(await first.TryMailAsync("shared@example.org", Ct));
        Assert.False(await second.TryMailAsync("shared@example.org", Ct));
        Assert.True(await first.TryRegisterAsync(Ct));
        Assert.False(await second.TryRegisterAsync(Ct));

        await using (var db = portal.Portal.Unscoped())
        {
            // The refused attempts took their counts back, and only hashes are stored.
            Assert.Equal(4, await db.MailCounts.CountAsync(Ct));
            Assert.DoesNotContain(await db.MailCounts.Select(m => m.Key).ToListAsync(Ct), k => k.Contains('@', StringComparison.Ordinal));
        }

        // Counts older than a day are removed by the retention job.
        portal.Clock.Advance(TimeSpan.FromHours(25));
        Assert.True(await second.TryMailAsync("shared@example.org", Ct));
        Assert.Equal(4, await first.PurgeAsync(Ct));
        await using (var db = portal.Portal.Unscoped())
        {
            Assert.Equal(1, await db.MailCounts.CountAsync(Ct));
        }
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
