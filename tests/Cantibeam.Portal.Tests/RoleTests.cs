using Microsoft.EntityFrameworkCore;
using Cantibeam.Portal.Services;

namespace Cantibeam.Portal.Tests;

/// <summary>Who does what in a service, and each member's coming tasks.</summary>
public sealed class RoleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Tasks_are_given_to_members_or_to_people_without_an_account()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner, "mark@example.org", "Mark Member");
        var today = DateOnly.FromDateTime(portal.Clock.GetUtcNow().UtcDateTime);
        var next = await portal.Schedules.CreateAsync(owner.Id, today.AddDays(3), "Advent", cancellationToken: Ct);
        var later = await portal.Schedules.CreateAsync(owner.Id, today.AddDays(10), "Christmas", cancellationToken: Ct);
        var past = await portal.Schedules.CreateAsync(owner.Id, today.AddDays(-3), "Last week", cancellationToken: Ct);

        // Any member may give tasks, without taking the edit lock.
        await portal.Roles.AddAsync(member.Id, later, "Sound", member.Id, null, Ct);
        await portal.Roles.AddAsync(member.Id, next, " Worship leader ", member.Id, null, Ct);
        portal.Clock.Advance(TimeSpan.FromSeconds(1)); // Listed in the order they were added.
        await portal.Roles.AddAsync(owner.Id, next, "Reader", null, "Grandma Jo", Ct);
        await portal.Roles.AddAsync(owner.Id, past, "Projection", member.Id, null, Ct);

        var roles = await portal.Roles.ListAsync(member.Id, next, Ct);
        Assert.Equal([("Worship leader", "Mark Member", true), ("Reader", "Grandma Jo", false)], roles.Select(r => (r.Role, r.PersonName, r.Mine)));
        Assert.Equal(["Mark Member", "Olivia Owner"], (await portal.Roles.PeopleAsync(owner.Id, Ct)).Select(p => p.Name).Order());

        // Coming tasks only, soonest first.
        var tasks = await portal.Roles.MyTasksAsync(member.Id, cancellationToken: Ct);
        Assert.Equal([("Advent", "Worship leader"), ("Christmas", "Sound")], tasks.Select(t => (t.Title, t.Role)));
        Assert.Empty(await portal.Roles.MyTasksAsync(owner.Id, cancellationToken: Ct));

        await Assert.ThrowsAsync<PortalException>(() => portal.Roles.AddAsync(owner.Id, next, " ", member.Id, null, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Roles.AddAsync(owner.Id, next, "Music", null, " ", Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Roles.AddAsync(owner.Id, next, "Music", Guid.NewGuid(), null, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Roles.AddAsync(owner.Id, Guid.NewGuid(), "Music", member.Id, null, Ct));

        await portal.Roles.RemoveAsync(owner.Id, roles[1].Id, Ct);
        Assert.Single(await portal.Roles.ListAsync(owner.Id, next, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Roles.RemoveAsync(owner.Id, roles[1].Id, Ct));

        // A member who leaves keeps their name in the task, but it is no longer theirs.
        await portal.Members.RemoveAsync(owner.Id, member.Id, Ct);
        var left = Assert.Single(await portal.Roles.ListAsync(owner.Id, next, Ct));
        Assert.Equal(("Mark Member", (Guid?)null), (left.PersonName, left.UserId));

        // When a schedule is removed after its date, its tasks go with it.
        Assert.Single(await portal.Roles.ListAsync(owner.Id, past, Ct));
        portal.Clock.Advance(TimeSpan.FromDays(15)); // Past the 14 days after "Last week", not after "Advent".
        await portal.Schedules.PurgeExpiredAsync(Ct);
        await using var db = portal.Portal.Unscoped();
        Assert.DoesNotContain(db.ScheduleRoles.IgnoreQueryFilters(), r => r.ScheduleId == past);
        Assert.Contains(db.ScheduleRoles.IgnoreQueryFilters(), r => r.ScheduleId == next);
    }

    [Fact]
    public async Task Another_organisation_cannot_see_or_change_tasks()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var stranger = await portal.RegisterAsync("stranger@example.org", "Other");
        var id = await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 12, 20), "Advent", cancellationToken: Ct);
        var role = await portal.Roles.AddAsync(owner.Id, id, "Sound", owner.Id, null, Ct);
        await Assert.ThrowsAsync<PortalException>(() => portal.Roles.ListAsync(stranger.Id, id, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Roles.AddAsync(stranger.Id, id, "Sound", stranger.Id, null, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Roles.RemoveAsync(stranger.Id, role, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Roles.AddAsync(owner.Id, id, "Sound", stranger.Id, null, Ct));
    }

    [Fact]
    public async Task A_service_holds_a_limited_number_of_tasks()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var id = await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 12, 20), "Advent", cancellationToken: Ct);
        for (var i = 0; i < Services.Planning.RoleService.MaxRoles; i++)
        {
            await portal.Roles.AddAsync(owner.Id, id, "Task " + i, owner.Id, null, Ct);
        }

        await Assert.ThrowsAsync<PortalException>(() => portal.Roles.AddAsync(owner.Id, id, "One more", owner.Id, null, Ct));
    }
}
