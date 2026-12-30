using Cantibeam.Core.Songs;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Planning;
using Microsoft.EntityFrameworkCore;

namespace Cantibeam.Portal.Tests;

/// <summary>Answers to tasks, days away, a member's own notes on songs and proposed songs.</summary>
public sealed class TeamFeatureTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_member_answers_a_task_and_the_planner_sees_who_cannot()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner, "mark@example.org", "Mark Member");
        var today = DateOnly.FromDateTime(portal.Clock.GetUtcNow().UtcDateTime);
        var service = await portal.Schedules.CreateAsync(owner.Id, today.AddDays(3), "Advent", cancellationToken: Ct);
        var sound = await portal.Roles.AddAsync(owner.Id, service, "Sound", member.Id, null, Ct);
        var reader = await portal.Roles.AddAsync(owner.Id, service, "Reader", null, "Grandma Jo", Ct);

        var task = Assert.Single(await portal.Roles.MyTasksAsync(member.Id, cancellationToken: Ct));
        Assert.Equal((sound, RoleAnswer.None, false), (task.RoleId, task.Answer, task.ChangedByMe));
        Assert.Empty(await portal.Roles.DeclinedAsync(owner.Id, cancellationToken: Ct));

        // Only the member the task is given to answers it; a task of someone without an account has no answer.
        await Assert.ThrowsAsync<PortalException>(() => portal.Roles.AnswerAsync(owner.Id, sound, true, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Roles.AnswerAsync(owner.Id, reader, true, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Roles.AnswerAsync(member.Id, Guid.NewGuid(), true, Ct));

        await portal.Roles.AnswerAsync(member.Id, sound, true, Ct);
        Assert.Equal(RoleAnswer.Accepted, (await portal.Roles.ListAsync(owner.Id, service, Ct)).Single(r => r.Id == sound).Answer);
        Assert.Empty(await portal.Roles.DeclinedAsync(owner.Id, cancellationToken: Ct));

        // No after all: every member sees the task needs someone else.
        await portal.Roles.AnswerAsync(member.Id, sound, false, Ct);
        var (declined, who) = Assert.Single(await portal.Roles.DeclinedAsync(owner.Id, cancellationToken: Ct));
        Assert.Equal(("Advent", "Sound", "Mark Member"), (declined.Title, declined.Role, who));
        Assert.Equal(RoleAnswer.Declined, Assert.Single(await portal.Roles.MyTasksAsync(member.Id, cancellationToken: Ct)).Answer);

        // Taking the answer back leaves the task open again.
        await portal.Roles.AnswerAsync(member.Id, sound, null, Ct);
        Assert.Equal(RoleAnswer.None, Assert.Single(await portal.Roles.MyTasksAsync(member.Id, cancellationToken: Ct)).Answer);
        Assert.Empty(await portal.Roles.DeclinedAsync(owner.Id, cancellationToken: Ct));
    }

    [Fact]
    public async Task Days_away_show_the_planner_who_is_not_there()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner, "mark@example.org", "Mark Member");
        var today = DateOnly.FromDateTime(portal.Clock.GetUtcNow().UtcDateTime);

        var holiday = await portal.Availability.AddAsync(member.Id, today.AddDays(5), today.AddDays(12), " Holiday ", Ct);
        await portal.Availability.AddAsync(member.Id, today.AddDays(1), today.AddDays(1), null, Ct);

        // Soonest first, and only the member's own, with the reason.
        Assert.Equal([(today.AddDays(1), ""), (today.AddDays(5), "Holiday")], (await portal.Availability.MineAsync(member.Id, Ct)).Select(a => (a.From, a.Reason)));
        Assert.Empty(await portal.Availability.MineAsync(owner.Id, Ct));

        // The planner sees who is away on a day, on the first and the last day too.
        Assert.Equal([member.Id], await portal.Availability.AwayOnAsync(owner.Id, today.AddDays(5), Ct));
        Assert.Equal([member.Id], await portal.Availability.AwayOnAsync(owner.Id, today.AddDays(12), Ct));
        Assert.Empty(await portal.Availability.AwayOnAsync(owner.Id, today.AddDays(13), Ct));

        var service = await portal.Schedules.CreateAsync(owner.Id, today.AddDays(6), "Advent", cancellationToken: Ct);
        await portal.Roles.AddAsync(owner.Id, service, "Sound", member.Id, null, Ct);
        portal.Clock.Advance(TimeSpan.FromSeconds(1)); // Listed in the order they were added.
        await portal.Roles.AddAsync(owner.Id, service, "Reader", owner.Id, null, Ct);
        Assert.Equal([("Sound", true), ("Reader", false)], (await portal.Roles.ListAsync(owner.Id, service, Ct)).Select(r => (r.Role, r.Away)));

        // Days that make no sense are refused.
        await Assert.ThrowsAsync<PortalException>(() => portal.Availability.AddAsync(member.Id, today.AddDays(3), today.AddDays(2), null, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Availability.AddAsync(member.Id, today.AddDays(-3), today.AddDays(-2), null, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Availability.AddAsync(member.Id, today, today.AddDays(400), null, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Availability.AddAsync(member.Id, today, today, new string('r', 201), Ct));

        // Nobody removes someone else's days.
        await Assert.ThrowsAsync<PortalException>(() => portal.Availability.RemoveAsync(owner.Id, holiday, Ct));
        await portal.Availability.RemoveAsync(member.Id, holiday, Ct);
        Assert.Empty(await portal.Availability.AwayOnAsync(owner.Id, today.AddDays(6), Ct));
    }

    [Fact]
    public async Task A_note_on_a_song_is_the_members_own()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner, "mark@example.org", "Mark Member");
        var song = await portal.Songs.SaveAsync(owner.Id, new Song { Title = "Amazing Grace", Lyrics = "Line" }, Ct);
        var other = await portal.Songs.SaveAsync(owner.Id, new Song { Title = "Be Thou My Vision", Lyrics = "Line" }, Ct);

        Assert.Equal("Capo 2,\nintro twice", await portal.SongNotes.SaveAsync(member.Id, song, " Capo 2,\r\nintro twice ", Ct));
        Assert.Equal("Capo 2,\nintro twice", await portal.SongNotes.GetAsync(member.Id, song, Ct));
        Assert.Equal(string.Empty, await portal.SongNotes.GetAsync(owner.Id, song, Ct));
        await portal.SongNotes.SaveAsync(owner.Id, song, "Slow", Ct);
        Assert.Equal([(song, "Capo 2,\nintro twice")], (await portal.SongNotes.GetAsync(member.Id, [song, other], Ct)).Select(n => (n.Key, n.Value)));

        // Writing again replaces, an empty note removes; a note needs a song of this church and stays short.
        await portal.SongNotes.SaveAsync(member.Id, song, "Capo 3", Ct);
        Assert.Equal("Capo 3", await portal.SongNotes.GetAsync(member.Id, song, Ct));
        await portal.SongNotes.SaveAsync(member.Id, song, "  ", Ct);
        Assert.Equal(string.Empty, await portal.SongNotes.GetAsync(member.Id, song, Ct));
        Assert.Equal("Slow", await portal.SongNotes.GetAsync(owner.Id, song, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.SongNotes.SaveAsync(member.Id, Guid.NewGuid(), "x", Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.SongNotes.SaveAsync(member.Id, song, new string('n', 2001), Ct));
    }

    [Fact]
    public async Task Songs_are_proposed_for_a_service_and_set_aside()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner, "mark@example.org", "Mark Member");
        var today = DateOnly.FromDateTime(portal.Clock.GetUtcNow().UtcDateTime);
        var service = await portal.Schedules.CreateAsync(owner.Id, today.AddDays(3), "Advent", cancellationToken: Ct);
        var song = await portal.Songs.SaveAsync(owner.Id, new Song { Title = "Amazing Grace", Author = "John Newton", Lyrics = "Line" }, Ct);
        var second = await portal.Songs.SaveAsync(owner.Id, new Song { Title = "Be Thou My Vision", Lyrics = "Line" }, Ct);

        var proposal = await portal.Proposals.ProposeAsync(member.Id, service, song, " After the sermon ", Ct);
        var seen = Assert.Single(await portal.Proposals.ListAsync(owner.Id, service, Ct));
        Assert.Equal((proposal, song, "Amazing Grace", "John Newton", "Mark Member", "After the sermon", false),
            (seen.Id, seen.SongId, seen.Title, seen.Author, seen.ProposedBy, seen.Note, seen.Mine));
        Assert.True(Assert.Single(await portal.Proposals.ListAsync(member.Id, service, Ct)).Mine);
        Assert.Equal((service, song), await portal.Proposals.FindAsync(owner.Id, proposal, Ct));

        // Not twice, not a song or a service that is not there, and the note stays short.
        await Assert.ThrowsAsync<PortalException>(() => portal.Proposals.ProposeAsync(owner.Id, service, song, null, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Proposals.ProposeAsync(member.Id, service, Guid.NewGuid(), null, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Proposals.ProposeAsync(member.Id, Guid.NewGuid(), second, null, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Proposals.ProposeAsync(member.Id, service, second, new string('n', 301), Ct));

        await portal.Proposals.RemoveAsync(owner.Id, proposal, Ct);
        Assert.Empty(await portal.Proposals.ListAsync(owner.Id, service, Ct));

        // A service that is deleted for good takes its proposals along.
        await portal.Proposals.ProposeAsync(member.Id, service, second, null, Ct);
        await portal.Schedules.DeleteAsync(owner.Id, service, Ct);
        portal.Clock.Advance(ScheduleService.TrashLifetime + TimeSpan.FromHours(1));
        Assert.Equal(1, await portal.Schedules.PurgeExpiredAsync(Ct));
        await using var db = portal.Portal.Unscoped();
        Assert.Equal(0, await db.SongProposals.IgnoreQueryFilters().CountAsync(Ct));
    }

    [Fact]
    public async Task A_member_who_leaves_takes_answers_days_and_notes_along()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner, "mark@example.org", "Mark Member");
        var today = DateOnly.FromDateTime(portal.Clock.GetUtcNow().UtcDateTime);
        var service = await portal.Schedules.CreateAsync(owner.Id, today.AddDays(3), "Advent", cancellationToken: Ct);
        var song = await portal.Songs.SaveAsync(owner.Id, new Song { Title = "Amazing Grace", Lyrics = "Line" }, Ct);
        await portal.Availability.AddAsync(member.Id, today, today, "Away", Ct);
        await portal.SongNotes.SaveAsync(member.Id, song, "Mine", Ct);
        await portal.Proposals.ProposeAsync(member.Id, service, song, null, Ct);

        await portal.Members.RemoveAsync(owner.Id, member.Id, Ct);

        await using var db = portal.Portal.Unscoped();
        Assert.Equal(0, await db.Unavailabilities.IgnoreQueryFilters().CountAsync(Ct));
        Assert.Equal(0, await db.SongNotes.IgnoreQueryFilters().CountAsync(Ct));
        Assert.Equal(0, await db.SongProposals.IgnoreQueryFilters().CountAsync(Ct));
    }
}
