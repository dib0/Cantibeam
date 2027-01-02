using Cantibeam.Portal.Data;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Cantibeam.Portal.Services.Planning;

/// <summary>A task in a service and who does it.</summary>
/// <param name="Answer">What the member said to it; always <see cref="RoleAnswer.None"/> for someone without an account.</param>
/// <param name="Away">True when the member noted that they are away on the day of the service.</param>
public sealed record RoleView(Guid Id, string Role, Guid? UserId, string PersonName, bool Mine, RoleAnswer Answer = RoleAnswer.None, bool Away = false);

/// <summary>A task of the user in a coming service.</summary>
/// <param name="Modified">When the schedule was last changed.</param>
/// <param name="ChangedByMe">True when the user made the schedule's last change.</param>
public sealed record TaskView(
    Guid ScheduleId, DateOnly Date, string Title, string Role, Guid RoleId = default, RoleAnswer Answer = RoleAnswer.None, DateTimeOffset Modified = default, bool ChangedByMe = false);

/// <summary>
/// Who does what in a service (worship leader, reader, sound, projection): a member, or someone without an account.
/// Any member may change them, without taking the schedule's edit lock: they are not part of its items.
/// </summary>
public sealed class RoleService(PortalDb portal)
{
    /// <summary>The most tasks one service holds.</summary>
    public const int MaxRoles = 40;

    // The texts below give 100 as a number, so the translation check finds them; it is ScheduleRole.MaxLength.

    /// <summary>The members who can be given a task: id and name, by name.</summary>
    public async Task<IReadOnlyList<(Guid Id, string Name)>> PeopleAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var people = await db.Users.AsNoTracking().Where(u => u.OrganisationId == db.CurrentOrganisationId).Select(u => new { u.Id, u.DisplayName })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. people.OrderBy(p => p.DisplayName, StringComparer.CurrentCultureIgnoreCase).Select(p => (p.Id, p.DisplayName))];
    }

    /// <summary>The tasks in a service, in the order they were added.</summary>
    public async Task<IReadOnlyList<RoleView>> ListAsync(Guid userId, Guid scheduleId, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        await RequireScheduleAsync(db, scheduleId, cancellationToken).ConfigureAwait(false);
        var roles = await db.ScheduleRoles.AsNoTracking().Where(r => r.ScheduleId == scheduleId).OrderBy(r => r.CreatedAt).ThenBy(r => r.Role)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var ids = roles.Where(r => r.UserId is not null).Select(r => r.UserId!.Value).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id) && u.OrganisationId == db.CurrentOrganisationId)
            .ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancellationToken).ConfigureAwait(false);
        var date = await db.Schedules.Where(s => s.Id == scheduleId).Select(s => s.Date).SingleAsync(cancellationToken).ConfigureAwait(false);
        var away = ids.Count == 0 ? [] : await AvailabilityService.AwayOnAsync(db, date, cancellationToken).ConfigureAwait(false);

        // A member's current name; someone who left keeps the name they had, as a plain name.
        return [.. roles.Select(r => r.UserId is { } id && names.TryGetValue(id, out var name)
            ? new RoleView(r.Id, r.Role, id, name, id == userId, r.Answer, away.Contains(id))
            : new RoleView(r.Id, r.Role, null, r.PersonName, false))];
    }

    /// <summary>
    /// The member says whether they do a task that is theirs: yes, no, or (with null) nothing yet. Only the member
    /// the task was given to answers it.
    /// </summary>
    public async Task AnswerAsync(Guid userId, Guid roleId, bool? accepted, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var role = await db.ScheduleRoles.SingleOrDefaultAsync(r => r.Id == roleId, cancellationToken).ConfigureAwait(false) ?? throw PortalException.NotFound();
        if (role.UserId != userId)
        {
            throw PortalException.Forbidden();
        }

        role.Answer = accepted switch { true => RoleAnswer.Accepted, false => RoleAnswer.Declined, null => RoleAnswer.None };
        role.AnsweredAt = accepted is null ? null : portal.Now;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Tasks in services from today on that a member said no to, soonest first: what whoever plans has to find
    /// someone else for.
    /// </summary>
    public async Task<IReadOnlyList<(TaskView Task, string PersonName)>> DeclinedAsync(Guid userId, int max = 10, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var today = DateOnly.FromDateTime(portal.Now.UtcDateTime);
        var declined = await (from r in db.ScheduleRoles
                              join s in db.Schedules on r.ScheduleId equals s.Id
                              join u in db.Users on r.UserId equals u.Id
                              where r.Answer == RoleAnswer.Declined && s.Date >= today
                              select new { s.Id, s.Date, s.Title, r.Role, RoleId = r.Id, u.DisplayName })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. declined.OrderBy(t => t.Date).ThenBy(t => t.Title, StringComparer.CurrentCulture).Take(max)
            .Select(t => (new TaskView(t.Id, t.Date, t.Title, t.Role, t.RoleId, RoleAnswer.Declined), t.DisplayName))];
    }

    /// <summary>
    /// Adds a task to a service, done by the member <paramref name="memberId"/> or, without one, by
    /// <paramref name="personName"/> (someone without an account). Returns its id.
    /// </summary>
    public async Task<Guid> AddAsync(Guid userId, Guid scheduleId, string role, Guid? memberId, string? personName, CancellationToken cancellationToken = default)
    {
        var task = Organisations.OrganisationService.RequireText(role, 100, "Enter the task, such as worship leader.");
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        await RequireScheduleAsync(db, scheduleId, cancellationToken).ConfigureAwait(false);
        string name;
        if (memberId is { } id)
        {
            name = await db.Users.Where(u => u.Id == id && u.OrganisationId == db.CurrentOrganisationId).Select(u => u.DisplayName)
                .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false) ?? throw PortalException.NotFound();
        }
        else
        {
            name = Organisations.OrganisationService.RequireText(personName, 100, "Choose a member, or enter the name of who does it.");
        }

        if (await db.ScheduleRoles.CountAsync(r => r.ScheduleId == scheduleId, cancellationToken).ConfigureAwait(false) >= MaxRoles)
        {
            throw PortalException.Invalid("A service holds at most {0} tasks.", MaxRoles);
        }

        var added = new ScheduleRole
        {
            OrganisationId = db.CurrentOrganisationId,
            ScheduleId = scheduleId,
            Role = task,
            UserId = memberId,
            PersonName = name,
            CreatedAt = portal.Now,
        };
        db.ScheduleRoles.Add(added);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return added.Id;
    }

    /// <summary>How far back and ahead other services count for a proposed roster, in days.</summary>
    public const int RosterDays = 366;

    /// <summary>
    /// Proposes who could do the tasks this service does not have yet. The tasks are those of the nearest other
    /// service that has tasks (the last one before it, or else the first one after it); for each,
    /// <see cref="RosterPlanner"/> picks the member whose turn it is. Nothing is saved: the caller adds what the
    /// planner accepts with <see cref="AddAsync"/>. Empty when there is no other service with tasks, or this one
    /// has them all.
    /// </summary>
    public async Task<IReadOnlyList<RosterProposal>> ProposeAsync(Guid userId, Guid scheduleId, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var date = await db.Schedules.Where(s => s.Id == scheduleId).Select(s => (DateOnly?)s.Date).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false)
                   ?? throw PortalException.NotFound();
        var from = date.AddDays(-RosterDays);
        var to = date.AddDays(RosterDays);
        var all = await (from r in db.ScheduleRoles.AsNoTracking()
                         join s in db.Schedules.AsNoTracking() on r.ScheduleId equals s.Id
                         where s.Date >= @from && s.Date <= to
                         select new { r.ScheduleId, s.Date, r.Role, r.UserId, r.Answer, r.CreatedAt })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var here = all.Where(r => r.ScheduleId == scheduleId).ToList();
        var others = all.Where(r => r.ScheduleId != scheduleId).ToList();

        // The tasks a service usually has: those of the last service before this one, or else of the first one after.
        var example = others.Where(r => r.Date <= date).OrderByDescending(r => r.Date).ThenBy(r => r.ScheduleId).Select(r => (Guid?)r.ScheduleId).FirstOrDefault()
                      ?? others.OrderBy(r => r.Date).ThenBy(r => r.ScheduleId).Select(r => (Guid?)r.ScheduleId).FirstOrDefault();
        if (example is null)
        {
            return [];
        }

        var usual = others.Where(r => r.ScheduleId == example).OrderBy(r => r.CreatedAt).ThenBy(r => r.Role, StringComparer.Ordinal).Select(r => r.Role).ToList();
        var missing = RosterPlanner.Missing(usual, [.. here.Select(r => r.Role)]);
        if (missing.Count == 0 || here.Count + missing.Count > MaxRoles)
        {
            return [];
        }

        var names = await db.Users.AsNoTracking().Where(u => u.OrganisationId == db.CurrentOrganisationId)
            .ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancellationToken).ConfigureAwait(false);
        var away = await AvailabilityService.AwayOnAsync(db, date, cancellationToken).ConfigureAwait(false);
        // A task someone said no to was not their turn.
        var turns = others.Where(r => r.UserId is not null && r.Answer != RoleAnswer.Declined).Select(r => new RosterTurn(r.Role, r.UserId!.Value, r.Date)).ToList();
        return RosterPlanner.Propose(date, missing, turns, names, away, here.Where(r => r.UserId is not null).Select(r => r.UserId!.Value).ToHashSet());
    }

    /// <summary>Removes a task from a service.</summary>
    public async Task RemoveAsync(Guid userId, Guid roleId, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        if (await db.ScheduleRoles.Where(r => r.Id == roleId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false) == 0)
        {
            throw PortalException.NotFound();
        }
    }

    /// <summary>The user's tasks in services from today on, soonest first.</summary>
    public async Task<IReadOnlyList<TaskView>> MyTasksAsync(Guid userId, int max = 10, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var today = DateOnly.FromDateTime(portal.Now.UtcDateTime);
        var tasks = await (from r in db.ScheduleRoles
                           join s in db.Schedules on r.ScheduleId equals s.Id
                           where r.UserId == userId && s.Date >= today
                           select new { s.Id, s.Date, s.Title, r.Role, RoleId = r.Id, r.Answer, s.Modified, s.ModifiedById })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. tasks.OrderBy(t => t.Date).ThenBy(t => t.Title, StringComparer.CurrentCulture).Take(max)
            .Select(t => new TaskView(t.Id, t.Date, t.Title, t.Role, t.RoleId, t.Answer, t.Modified, t.ModifiedById == userId))];
    }

    private async Task<PortalDbContext> MemberDbAsync(Guid userId, CancellationToken cancellationToken) =>
        (await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false)).Db;

    private static async Task RequireScheduleAsync(PortalDbContext db, Guid scheduleId, CancellationToken cancellationToken)
    {
        if (!await db.Schedules.AnyAsync(s => s.Id == scheduleId, cancellationToken).ConfigureAwait(false))
        {
            throw PortalException.NotFound();
        }
    }
}
