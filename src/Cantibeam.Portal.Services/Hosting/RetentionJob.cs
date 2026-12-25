using System.Diagnostics.CodeAnalysis;
using Cantibeam.Portal.Services.Mail;
using Cantibeam.Portal.Services.Organisations;
using Cantibeam.Portal.Services.Planning;
using Cantibeam.Portal.Services.Security;
using Cantibeam.Portal.Services.Sync;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Cantibeam.Portal.Services.Hosting;

/// <summary>
/// The clean-up the portal promises: schedules (with files) past their retention, organisations past their
/// restore period, registrations never confirmed, and expired codes and tokens. Runs shortly after start and then every hour.
/// With several instances of the portal on one database, a <see cref="JobLeases">lease</see> lets one instance at a
/// time run it, about once an hour for the portal as a whole.
/// </summary>
public sealed class RetentionJob(IServiceScopeFactory scopes, JobLeases leases, TimeProvider clock, ILogger<RetentionJob> logger) : BackgroundService
{
    /// <summary>Time between runs.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    /// <summary>The name of the job's lease.</summary>
    public const string LeaseName = "retention";

    /// <summary>
    /// How long a run keeps the lease. It is not given back after the run, so other instances skip their turn in the
    /// same hour; it is a little shorter than <see cref="Interval"/>, so the holder's next turn finds it free, and an
    /// instance that stopped is taken over within the hour.
    /// </summary>
    public static readonly TimeSpan LeaseTime = Interval - TimeSpan.FromMinutes(5);

    /// <summary>
    /// Runs the clean-up when this instance gets the lease. Returns what was removed, or null when another instance
    /// holds the lease and runs it.
    /// </summary>
    public async Task<(int Schedules, int Organisations, int Tokens, int Unconfirmed)?> RunIfLeasedAsync(CancellationToken cancellationToken)
    {
        if (!await leases.TryAcquireAsync(LeaseName, LeaseTime, cancellationToken).ConfigureAwait(false))
        {
            logger.LogDebug("Retention skipped: another instance holds the lease");
            return null;
        }

        return await RunOnceAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Tombstones of library songs and files are kept this long, then removed.</summary>
    public static readonly TimeSpan TombstoneLifetime = TimeSpan.FromDays(90);

    /// <summary>Runs every clean-up once. Returns what was removed, for logging and tests.</summary>
    public async Task<(int Schedules, int Organisations, int Tokens, int Unconfirmed)> RunOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var schedules = await services.GetRequiredService<ScheduleService>().PurgeExpiredAsync(cancellationToken).ConfigureAwait(false);
        var organisations = await services.GetRequiredService<OrganisationService>().PurgeDeletedAsync(cancellationToken).ConfigureAwait(false);
        var unconfirmed = await services.GetRequiredService<EmailConfirmationService>().PurgeUnconfirmedAsync(cancellationToken).ConfigureAwait(false);
        await services.GetRequiredService<AuditLog>().PurgeAsync(cancellationToken).ConfigureAwait(false);
        await services.GetRequiredService<AppLinkService>().PurgeUnusedClientsAsync(cancellationToken).ConfigureAwait(false);
        await services.GetRequiredService<MailThrottle>().PurgeAsync(cancellationToken).ConfigureAwait(false);
        await services.GetRequiredService<Chat.ChatService>().PurgeFilesAsync(cancellationToken).ConfigureAwait(false);
        await services.GetRequiredService<Chat.ChatSafety>().PurgeReportsAsync(cancellationToken).ConfigureAwait(false);
        var portal = services.GetRequiredService<PortalDb>();
        var now = clock.GetUtcNow();
        int tokens;
        await using (var db = portal.Unscoped())
        {
            tokens = await db.AppTokens.Where(t => t.ExpiresAt < now).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            tokens += await db.AuthorisationCodes.Where(c => c.ExpiresAt < now).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            var before = now - TombstoneLifetime;
            await db.Songs.IgnoreQueryFilters().Where(s => s.Deleted && s.Modified < before).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await db.LibraryFiles.IgnoreQueryFilters().Where(f => f.Deleted && f.Modified < before).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await db.Invitations.IgnoreQueryFilters().Where(i => i.ExpiresAt < before).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }

        if (schedules + organisations > 0)
        {
            logger.LogInformation("Retention removed {Schedules} schedules and {Organisations} organisations", schedules, organisations);
        }

        return (schedules, organisations, tokens, unconfirmed);
    }

    [ExcludeFromCodeCoverage(Justification = "The timer loop; RunOnceAsync is tested.")]
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(30), clock, stoppingToken).ConfigureAwait(false);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunIfLeasedAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Keep going: one failed run must not stop the clean-up for good.
                logger.LogError(ex, "Retention run failed");
            }

            await Task.Delay(Interval, clock, stoppingToken).ConfigureAwait(false);
        }
    }
}
