using System.Data.Common;
using Cantibeam.Portal.Services.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Cantibeam.Portal.Services.Hosting;

/// <summary>
/// The health of the portal for <c>/health</c>: the database answers and the data directory (encrypted files,
/// keys) can be written, and the master key opens the organisations' data keys. A load balancer or container
/// platform takes an unhealthy instance out of service.
/// </summary>
public sealed class PortalHealthCheck(PortalDb portal, IOptions<PortalOptions> options, KeyRing keys) : IHealthCheck
{
    private const string Unreachable = "The database cannot be reached.";

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        await using (var db = portal.Unscoped())
        {
            if (!await db.Database.CanConnectAsync(cancellationToken).ConfigureAwait(false))
            {
                return HealthCheckResult.Unhealthy(Unreachable);
            }

            // A master key that changed (lost settings, a new keys/master.key) leaves every organisation's files and
            // secrets unreadable; any one organisation shows it.
            byte[]? wrapped;
            try
            {
                wrapped = await db.Organisations.AsNoTracking().OrderBy(o => o.Id).Select(o => o.WrappedDataKey).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbException)
            {
                // The server went away between the two questions: an answer, not an error with a stack trace.
                return HealthCheckResult.Unhealthy(Unreachable);
            }

            try
            {
                if (wrapped is { Length: > 0 })
                {
                    keys.UnwrapDataKey(wrapped);
                }
            }
            catch (PortalException)
            {
                return HealthCheckResult.Unhealthy("The master key does not open the stored data.");
            }
        }

        var probe = Path.Combine(options.Value.DataPath, $".health-{Guid.NewGuid():N}");
        try
        {
            await File.WriteAllBytesAsync(probe, [1], cancellationToken).ConfigureAwait(false);
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // No details in the answer: /health is public.
            return HealthCheckResult.Unhealthy("The data directory cannot be written.");
        }

        return HealthCheckResult.Healthy();
    }
}
