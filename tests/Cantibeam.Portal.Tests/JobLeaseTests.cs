using Cantibeam.Portal.Services.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cantibeam.Portal.Tests;

/// <summary>Leases that let one instance of the portal at a time run a background job.</summary>
public sealed class JobLeaseTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task One_instance_at_a_time_holds_a_lease()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var first = new JobLeases(portal.Portal, portal.Clock);
        var second = new JobLeases(portal.Portal, portal.Clock);
        Assert.NotEqual(first.Holder, second.Holder);

        Assert.True(await first.TryAcquireAsync("job", TimeSpan.FromMinutes(10), Ct));
        Assert.False(await second.TryAcquireAsync("job", TimeSpan.FromMinutes(10), Ct));
        Assert.True(await first.TryAcquireAsync("job", TimeSpan.FromMinutes(10), Ct));
        Assert.True(await second.TryAcquireAsync("other job", TimeSpan.FromMinutes(10), Ct));

        // Once it runs out, another instance takes it over.
        portal.Clock.Advance(TimeSpan.FromMinutes(10));
        Assert.True(await second.TryAcquireAsync("job", TimeSpan.FromMinutes(10), Ct));
        Assert.False(await first.TryAcquireAsync("job", TimeSpan.FromMinutes(10), Ct));

        await using var db = portal.Portal.Unscoped();
        Assert.Equal(second.Holder, (await db.JobLeases.SingleAsync(l => l.Name == "job", Ct)).Holder);
        await Assert.ThrowsAsync<ArgumentException>(() => first.TryAcquireAsync(" ", TimeSpan.FromMinutes(1), Ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => first.TryAcquireAsync("job", TimeSpan.Zero, Ct));
    }

    [Fact]
    public async Task Instances_starting_together_get_the_first_lease_once()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var instances = Enumerable.Range(0, 8).Select(_ => new JobLeases(portal.Portal, portal.Clock)).ToList();
        var results = await Task.WhenAll(instances.Select(i => i.TryAcquireAsync("start", TimeSpan.FromMinutes(5), Ct)));
        Assert.Single(results, r => r);
    }

    [Fact]
    public async Task The_retention_job_runs_on_one_instance_an_hour()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var scopes = portal.Get<Microsoft.Extensions.DependencyInjection.IServiceScopeFactory>();
        var first = new RetentionJob(scopes, new JobLeases(portal.Portal, portal.Clock), portal.Clock, NullLogger<RetentionJob>.Instance);
        var second = new RetentionJob(scopes, new JobLeases(portal.Portal, portal.Clock), portal.Clock, NullLogger<RetentionJob>.Instance);

        Assert.NotNull(await first.RunIfLeasedAsync(Ct));
        Assert.Null(await second.RunIfLeasedAsync(Ct));

        // An hour later the lease has run out: whichever instance comes first runs it.
        portal.Clock.Advance(RetentionJob.Interval);
        Assert.NotNull(await second.RunIfLeasedAsync(Ct));
        Assert.Null(await first.RunIfLeasedAsync(Ct));
    }
}
