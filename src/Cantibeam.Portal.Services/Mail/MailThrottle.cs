using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Cantibeam.Portal.Services.Mail;

/// <summary>
/// Keeps the portal from being used to send mail to other people's addresses: each address gets at most
/// <see cref="MailsPerAddressPerDay"/> account mails (confirmation, password reset, invitation) a day, and the
/// whole portal accepts at most <see cref="PortalOptions.MaxRegistrationsPerHour"/> new registrations an hour.
/// The counts live in the database (<see cref="MailCount"/>, addresses only as a hash, kept a day), so the limits
/// hold for the portal as a whole, also with several instances.
/// </summary>
public sealed class MailThrottle(PortalDb portal, TimeProvider clock, IOptions<PortalOptions> options)
{
    /// <summary>The most account mails one address gets in 24 hours.</summary>
    public const int MailsPerAddressPerDay = 3;

    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    /// <summary>The most note mails one address gets in 24 hours; more notes wait on the portal.</summary>
    public const int NoteMailsPerAddressPerDay = 20;

    /// <summary>True, and counted, when another mail about a note may go to <paramref name="address"/> now.</summary>
    public Task<bool> TryNoteMailAsync(string address, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(address);
        return TryTakeAsync(MailCountKind.NoteMail, Secrets.Hash(address.Trim().ToUpperInvariant()), MailCount.Lifetime, NoteMailsPerAddressPerDay, cancellationToken);
    }

    /// <summary>True, and counted, when another account mail may go to <paramref name="address"/> now.</summary>
    public Task<bool> TryMailAsync(string address, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(address);
        var key = Secrets.Hash(address.Trim().ToUpperInvariant());
        return TryTakeAsync(MailCountKind.AccountMail, key, MailCount.Lifetime, MailsPerAddressPerDay, cancellationToken);
    }

    /// <summary>True, and counted, when the portal accepts another registration this hour.</summary>
    public Task<bool> TryRegisterAsync(CancellationToken cancellationToken = default) =>
        TryTakeAsync(MailCountKind.Registration, string.Empty, Hour, Math.Max(1, options.Value.MaxRegistrationsPerHour), cancellationToken);

    /// <summary>Removes counts older than <see cref="MailCount.Lifetime"/> (called by the retention job).</summary>
    public async Task<int> PurgeAsync(CancellationToken cancellationToken = default)
    {
        var before = clock.GetUtcNow() - MailCount.Lifetime;
        await using var db = portal.Unscoped();
        return await db.MailCounts.Where(m => m.At < before).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    // A sliding window. The new count is stored first and then everything in the window is counted, itself
    // included: when two instances do this at the same moment, both see both, so the limit is never passed (at
    // worst both refuse). A refused attempt takes its count back.
    private async Task<bool> TryTakeAsync(MailCountKind kind, string key, TimeSpan window, int limit, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var since = now - window;
        await using var db = portal.Unscoped();
        var count = new MailCount { Kind = kind, Key = key, At = now };
        db.MailCounts.Add(count);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        var inWindow = await db.MailCounts.CountAsync(m => m.Kind == kind && m.Key == key && m.At > since, cancellationToken).ConfigureAwait(false);
        if (inWindow <= limit)
        {
            return true;
        }

        await db.MailCounts.Where(m => m.Id == count.Id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        return false;
    }
}
