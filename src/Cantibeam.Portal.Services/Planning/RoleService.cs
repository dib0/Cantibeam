using Cantibeam.Portal.Data;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Cantibeam.Portal.Services.Planning;

/// <summary>A task in a service and who does it.</summary>
public sealed record RoleView(Guid Id, string Role, Guid? UserId, string PersonName, bool Mine);

/// <summary>A task of the user in a coming service.</summary>
public sealed record TaskView(Guid ScheduleId, DateOnly Date, string Title, string Role);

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

        // A member's current name; someone who left keeps the name they had, as a plain name.
        return [.. roles.Select(r => r.UserId is { } id && names.TryGetValue(id, out var name)
            ? new RoleView(r.Id, r.Role, id, name, id == userId)
            : new RoleView(r.Id, r.Role, null, r.PersonName, false))];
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
                           select new { s.Id, s.Date, s.Title, r.Role })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. tasks.OrderBy(t => t.Date).ThenBy(t => t.Title, StringComparer.CurrentCulture).Take(max).Select(t => new TaskView(t.Id, t.Date, t.Title, t.Role))];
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
