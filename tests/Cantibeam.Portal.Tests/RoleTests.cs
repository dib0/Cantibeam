using Microsoft.EntityFrameworkCore;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Planning;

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
    public async Task A_roster_is_proposed_from_who_did_each_task_and_who_is_away()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var mark = await portal.AddMemberAsync(owner, "mark@example.org", "Mark Member");
        var nora = await portal.AddMemberAsync(owner, "nora@example.org", "Nora Newcomer");
        var today = DateOnly.FromDateTime(portal.Clock.GetUtcNow().UtcDateTime);
        var first = await portal.Schedules.CreateAsync(owner.Id, today.AddDays(1), "First", cancellationToken: Ct);
        var second = await portal.Schedules.CreateAsync(owner.Id, today.AddDays(8), "Second", cancellationToken: Ct);
        var third = await portal.Schedules.CreateAsync(owner.Id, today.AddDays(15), "Third", cancellationToken: Ct);

        // Nothing to go by yet.
        Assert.Empty(await portal.Roles.ProposeAsync(owner.Id, third, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Roles.ProposeAsync(owner.Id, Guid.NewGuid(), Ct));

        async Task GiveAsync(Guid schedule, string role, PortalUser who)
        {
            await portal.Roles.AddAsync(owner.Id, schedule, role, who.Id, null, Ct);
            portal.Clock.Advance(TimeSpan.FromSeconds(1));
        }

        await GiveAsync(first, "Sound", mark);
        await GiveAsync(first, "Projection", nora);
        await GiveAsync(second, "Sound", nora);
        await GiveAsync(second, "Projection", mark);
        await portal.Roles.AddAsync(owner.Id, second, "Reader", null, "Grandma Jo", Ct);

        // The tasks of the last service before it; for each, whoever's turn is furthest away. Nothing is saved.
        var proposed = await portal.Roles.ProposeAsync(mark.Id, third, Ct);
        Assert.Equal([("Sound", "Mark Member", (DateOnly?)today.AddDays(1)), ("Projection", "Nora Newcomer", today.AddDays(1)), ("Reader", string.Empty, null)],
            proposed.Select(p => (p.Role, p.PersonName, p.LastTurn)));
        Assert.Null(proposed[2].UserId); // Nobody with an account read before.
        Assert.Empty(await portal.Roles.ListAsync(owner.Id, third, Ct));

        // Someone who is away that day is left out, and nobody gets two tasks: Nora takes the sound, nobody is left to project.
        await portal.Availability.AddAsync(mark.Id, today.AddDays(14), today.AddDays(16), "Holiday", Ct);
        proposed = await portal.Roles.ProposeAsync(owner.Id, third, Ct);
        Assert.Equal([("Sound", (Guid?)nora.Id), ("Projection", null), ("Reader", null)], proposed.Select(p => (p.Role, p.UserId)));

        // A task this service has already is not proposed again, in whatever capitals; a task someone declined was no turn.
        await portal.Roles.AddAsync(owner.Id, third, "sound", nora.Id, null, Ct);
        Assert.Equal(["Projection", "Reader"], (await portal.Roles.ProposeAsync(owner.Id, third, Ct)).Select(p => p.Role));
        var sound = (await portal.Roles.ListAsync(nora.Id, second, Ct)).Single(r => r.Role == "Sound");
        await portal.Roles.AnswerAsync(nora.Id, sound.Id, false, Ct);

        // The first service goes by the one after it, when none is before it.
        var zero = await portal.Schedules.CreateAsync(owner.Id, today, "Zero", cancellationToken: Ct);
        // Mark does the sound the day after, so it is Nora's turn, whose only turn left is two weeks away.
        Assert.Equal([("Sound", (Guid?)nora.Id), ("Projection", mark.Id)], (await portal.Roles.ProposeAsync(owner.Id, zero, Ct)).Select(p => (p.Role, p.UserId)));
    }

    [Fact]
    public void The_roster_prefers_the_longest_wait_then_the_fewest_turns_and_fills_a_task_named_twice()
    {
        var day = new DateOnly(2027, 3, 14);
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid();
        var names = new Dictionary<Guid, string> { [a] = "Anna", [b] = "Ben", [c] = "Cor" };
        RosterTurn[] turns =
        [
            new("Singer", a, day.AddDays(-7)), new("Singer", a, day.AddDays(-28)),
            new("Singer", b, day.AddDays(-21)),
            new("Singer", c, day.AddDays(-21)), new("Singer", c, day.AddDays(-35)),
            new("singer", b, day.AddDays(40)), // planned ahead, far off
            new("Drums", Guid.NewGuid(), day.AddDays(-7)), // no longer a member
        ];
        var none = new HashSet<Guid>();
        var proposed = RosterPlanner.Propose(day, ["Singer", "Singer", "Singer", "Singer", "Drums"], turns, names, none, none);
        // Ben and Cor both waited 21 days and had as many turns, so the name decides; Anna sang a week ago.
        Assert.Equal([b, c, a, null, null], proposed.Select(p => p.UserId));
        Assert.Equal(day.AddDays(-21), proposed[0].LastTurn);

        // A turn close after the service counts as much as one close before it.
        RosterTurn[] near = [new("Sound", a, day.AddDays(-20)), new("Sound", b, day.AddDays(-30)), new("Sound", b, day.AddDays(2))];
        Assert.Equal(a, RosterPlanner.Propose(day, ["Sound"], near, names, none, none)[0].UserId);
        Assert.Equal(b, RosterPlanner.Propose(day, ["Sound"], near, names, none, new HashSet<Guid> { a })[0].UserId);
        Assert.Equal(["Singer", "Sound"], RosterPlanner.Missing(["Sound", "Singer", "Singer", "Sound"], ["SINGER", "sound"]));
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
