using System.Security.Cryptography;
using Cantibeam.Portal.Data;
using Cantibeam.Portal.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Cantibeam.Portal.Services.Hosting;

/// <summary>
/// Leases on background jobs in the database, so that when several instances of the portal share a database
/// server, one instance at a time runs a job. Taking a lease is a single conditional update (or, the first time,
/// an insert that the primary key keeps unique), so two instances can never both get it.
/// </summary>
public sealed class JobLeases(PortalDb portal, TimeProvider clock)
{
    /// <summary>This instance: machine, process and a random part, so restarts and containers are told apart.</summary>
    public string Holder { get; } = $"{Environment.MachineName}:{Environment.ProcessId}:{Convert.ToHexString(RandomNumberGenerator.GetBytes(4))}";

    /// <summary>
    /// Takes the lease on <paramref name="job"/> for <paramref name="duration"/> when it is free, has run out or is
    /// already this instance's. Returns false when another instance holds it.
    /// </summary>
    public async Task<bool> TryAcquireAsync(string job, TimeSpan duration, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(job);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);
        var now = clock.GetUtcNow();
        var until = now + duration;
        await using var db = portal.Unscoped();
        var taken = await db.JobLeases
            .Where(l => l.Name == job && (l.ExpiresAt <= now || l.Holder == Holder))
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.Holder, Holder).SetProperty(l => l.ExpiresAt, until), cancellationToken)
            .ConfigureAwait(false);
        if (taken > 0)
        {
            return true;
        }

        if (await db.JobLeases.AnyAsync(l => l.Name == job, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        // The first run ever: insert the lease. Another instance doing the same at this moment makes this fail.
        db.JobLeases.Add(new JobLease { Name = job, Holder = Holder, ExpiresAt = until });
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateException)
        {
            return false;
        }
    }
}
