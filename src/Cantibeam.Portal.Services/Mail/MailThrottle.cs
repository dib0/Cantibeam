using Cantibeam.Portal.Services.Hosting;
using Microsoft.Extensions.Options;

namespace Cantibeam.Portal.Services.Mail;

/// <summary>
/// Keeps the portal from being used to send mail to other people's addresses: each address gets at most
/// <see cref="MailsPerAddressPerDay"/> account mails (confirmation, password reset, invitation) a day, and the
/// whole portal accepts at most <see cref="PortalOptions.MaxRegistrationsPerHour"/> new registrations an hour.
/// The counts are kept in memory, per instance of the portal.
/// </summary>
public sealed class MailThrottle(TimeProvider clock, IOptions<PortalOptions> options)
{
    /// <summary>The most account mails one address gets in 24 hours.</summary>
    public const int MailsPerAddressPerDay = 3;

    // Above this many tracked addresses, the ones without recent mail are forgotten.
    private const int PruneAbove = 10_000;
    private static readonly TimeSpan Day = TimeSpan.FromDays(1);
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    private readonly Dictionary<string, Queue<DateTimeOffset>> _mails = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<DateTimeOffset> _registrations = new();
    private readonly Lock _gate = new();

    /// <summary>True, and counted, when another account mail may go to <paramref name="address"/> now.</summary>
    public bool TryMail(string address)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(address);
        var now = clock.GetUtcNow();
        lock (_gate)
        {
            if (_mails.Count > PruneAbove)
            {
                foreach (var stale in _mails.Where(m => m.Value.All(t => now - t >= Day)).Select(m => m.Key).ToList())
                {
                    _mails.Remove(stale);
                }
            }

            var key = address.Trim();
            if (!_mails.TryGetValue(key, out var sent))
            {
                _mails[key] = sent = new Queue<DateTimeOffset>();
            }

            return TryTake(sent, now, Day, MailsPerAddressPerDay);
        }
    }

    /// <summary>True, and counted, when the portal accepts another registration this hour.</summary>
    public bool TryRegister()
    {
        lock (_gate)
        {
            return TryTake(_registrations, clock.GetUtcNow(), Hour, Math.Max(1, options.Value.MaxRegistrationsPerHour));
        }
    }

    // A sliding window: forget the moments older than the window, then allow one more if there is room.
    private static bool TryTake(Queue<DateTimeOffset> moments, DateTimeOffset now, TimeSpan window, int limit)
    {
        while (moments.Count > 0 && now - moments.Peek() >= window)
        {
            moments.Dequeue();
        }

        if (moments.Count >= limit)
        {
            return false;
        }

        moments.Enqueue(now);
        return true;
    }
}
