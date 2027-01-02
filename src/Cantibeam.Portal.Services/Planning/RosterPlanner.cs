namespace Cantibeam.Portal.Services.Planning;

/// <summary>A task a member did, or is down for, in another service.</summary>
public sealed record RosterTurn(string Role, Guid UserId, DateOnly Date);

/// <summary>
/// Who could do a task in a service: the member whose turn it is, or nobody (<c>UserId</c> null) when everyone who
/// did it before is away or has a task already.
/// </summary>
/// <param name="LastTurn">When this member last did this task before the service; null when only after it.</param>
public sealed record RosterProposal(string Role, Guid? UserId, string PersonName, DateOnly? LastTurn);

/// <summary>
/// Proposes who does what in a service, from who did each task in other services. No AI: for each task, of the
/// members who did it before, are not away that day and have no task in the service yet, the one whose nearest
/// turn (before or after) is furthest from this service. It only proposes; whoever plans decides.
/// </summary>
public static class RosterPlanner
{
    /// <param name="date">The day of the service.</param>
    /// <param name="tasks">The tasks to fill, in order; a task named twice is filled twice.</param>
    /// <param name="turns">Who did, or is down for, which task in the other services.</param>
    /// <param name="names">The members who can be given a task, with their names.</param>
    /// <param name="away">The members who are away that day.</param>
    /// <param name="busy">The members who have a task in this service already.</param>
    public static IReadOnlyList<RosterProposal> Propose(DateOnly date, IReadOnlyList<string> tasks, IReadOnlyList<RosterTurn> turns,
        IReadOnlyDictionary<Guid, string> names, IReadOnlySet<Guid> away, IReadOnlySet<Guid> busy)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(turns);
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(away);
        ArgumentNullException.ThrowIfNull(busy);
        var taken = new HashSet<Guid>(busy);
        var proposals = new List<RosterProposal>();
        foreach (var task in tasks)
        {
            var best = turns.Where(t => string.Equals(t.Role, task, StringComparison.OrdinalIgnoreCase) && names.ContainsKey(t.UserId) && !away.Contains(t.UserId) && !taken.Contains(t.UserId))
                .GroupBy(t => t.UserId)
                .Select(g => (
                    UserId: g.Key,
                    Gap: g.Min(t => Math.Abs(t.Date.DayNumber - date.DayNumber)),
                    Times: g.Count(),
                    Last: g.Where(t => t.Date <= date).Select(t => (DateOnly?)t.Date).Max()))
                // Furthest from a turn first; then who did it least often; then by name, so the answer is the same each time.
                .OrderByDescending(c => c.Gap).ThenBy(c => c.Times).ThenBy(c => names[c.UserId], StringComparer.OrdinalIgnoreCase).ThenBy(c => c.UserId)
                .Cast<(Guid UserId, int Gap, int Times, DateOnly? Last)?>().FirstOrDefault();
            if (best is { } chosen)
            {
                taken.Add(chosen.UserId);
                proposals.Add(new RosterProposal(task, chosen.UserId, names[chosen.UserId], chosen.Last));
            }
            else
            {
                proposals.Add(new RosterProposal(task, null, string.Empty, null));
            }
        }

        return proposals;
    }

    /// <summary>The <paramref name="usual"/> tasks that <paramref name="given"/> does not hold yet; a task named twice counts twice.</summary>
    public static IReadOnlyList<string> Missing(IReadOnlyList<string> usual, IReadOnlyList<string> given)
    {
        ArgumentNullException.ThrowIfNull(usual);
        ArgumentNullException.ThrowIfNull(given);
        var left = given.ToList();
        var missing = new List<string>();
        foreach (var task in usual)
        {
            var at = left.FindIndex(g => string.Equals(g, task, StringComparison.OrdinalIgnoreCase));
            if (at >= 0)
            {
                left.RemoveAt(at);
            }
            else
            {
                missing.Add(task);
            }
        }

        return missing;
    }
}
