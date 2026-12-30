using Cantibeam.Portal.Data;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Cantibeam.Portal.Services.Planning;

/// <summary>Days on which the member is away, both included.</summary>
public sealed record AwayView(Guid Id, DateOnly From, DateOnly To, string Reason);

/// <summary>
/// The days on which a member cannot take a task. Each member keeps their own; the others only see that someone is
/// away on the day of a service, never why.
/// </summary>
public sealed class AvailabilityService(PortalDb portal)
{
    /// <summary>The most periods one member keeps.</summary>
    public const int MaxPeriods = 50;

    /// <summary>The most days one period spans.</summary>
    public const int MaxDays = 366;

    /// <summary>The member's own periods that are not over yet, soonest first.</summary>
    public async Task<IReadOnlyList<AwayView>> MineAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var today = DateOnly.FromDateTime(portal.Now.UtcDateTime);
        var mine = await db.Unavailabilities.AsNoTracking().Where(u => u.UserId == userId && u.To >= today).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. mine.OrderBy(u => u.From).ThenBy(u => u.To).Select(u => new AwayView(u.Id, u.From, u.To, u.Reason))];
    }

    /// <summary>Notes that the member is away from <paramref name="from"/> to <paramref name="to"/>, both included. Returns its id.</summary>
    public async Task<Guid> AddAsync(Guid userId, DateOnly from, DateOnly to, string? reason, CancellationToken cancellationToken = default)
    {
        var why = (reason ?? string.Empty).Trim();
        var today = DateOnly.FromDateTime(portal.Now.UtcDateTime);
        if (to < from)
        {
            throw PortalException.Invalid("The last day must not be before the first day.");
        }

        if (to < today)
        {
            throw PortalException.Invalid("These days are over already.");
        }

        if (to.DayNumber - from.DayNumber >= MaxDays)
        {
            throw PortalException.Invalid("A period away is at most a year.");
        }

        if (why.Length > 200)
        {
            throw PortalException.Invalid("Keep the reason under 200 characters.");
        }

        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        // What is over makes room.
        await db.Unavailabilities.Where(u => u.UserId == userId && u.To < today).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        if (await db.Unavailabilities.CountAsync(u => u.UserId == userId, cancellationToken).ConfigureAwait(false) >= MaxPeriods)
        {
            throw PortalException.Invalid("You can keep at most {0} periods away. Remove one first.", MaxPeriods);
        }

        var added = new Unavailability { OrganisationId = db.CurrentOrganisationId, UserId = userId, From = from, To = to, Reason = why, CreatedAt = portal.Now };
        db.Unavailabilities.Add(added);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return added.Id;
    }

    /// <summary>Removes one of the member's own periods.</summary>
    public async Task RemoveAsync(Guid userId, Guid id, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        if (await db.Unavailabilities.Where(u => u.Id == id && u.UserId == userId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false) == 0)
        {
            throw PortalException.NotFound();
        }
    }

    /// <summary>The members of the organisation who are away on <paramref name="date"/>.</summary>
    public async Task<IReadOnlySet<Guid>> AwayOnAsync(Guid userId, DateOnly date, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        return await AwayOnAsync(db, date, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<HashSet<Guid>> AwayOnAsync(PortalDbContext db, DateOnly date, CancellationToken cancellationToken) =>
        [.. await db.Unavailabilities.AsNoTracking().Where(u => u.From <= date && u.To >= date).Select(u => u.UserId).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false)];

    private async Task<PortalDbContext> MemberDbAsync(Guid userId, CancellationToken cancellationToken) =>
        (await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false)).Db;
}
