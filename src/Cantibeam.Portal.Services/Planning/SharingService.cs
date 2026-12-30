using System.Globalization;
using System.Text;
using Cantibeam.Core.Schedules;
using Cantibeam.Portal.Data;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Security;
using Cantibeam.Sync.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Cantibeam.Portal.Services.Planning;

/// <summary>A schedule as a share link shows it: read-only, for musicians and readers without an account.</summary>
public sealed record SharedSchedule(DateOnly Date, string Title, string OrganisationName, string Language, IReadOnlyList<ScheduleItem> Items);

/// <summary>
/// Links that work without signing in: a read-only order of service for one schedule, and a calendar feed of an
/// organisation's services. Each link holds a token made from the portal's master key (see
/// <see cref="KeyRing.LinkToken"/>); a new link ends the old one, and stopping ends it at once.
/// </summary>
public sealed class SharingService(PortalDb portal, KeyRing keys)
{
    private const string SchedulePurpose = "schedule";
    private const string CalendarPurpose = "calendar";

    /// <summary>The path of a schedule's share link (after the portal address), or null when it is not shared.</summary>
    public async Task<string?> ShareLinkAsync(Guid userId, Guid scheduleId, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var schedule = await FindAsync(db, scheduleId, cancellationToken).ConfigureAwait(false);
        return SharePath(schedule);
    }

    /// <summary>Shares a schedule, or makes a new link for it (the old one stops working). Returns the link's path.</summary>
    public async Task<string> ShareAsync(Guid userId, Guid scheduleId, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var schedule = await FindAsync(db, scheduleId, cancellationToken).ConfigureAwait(false);
        schedule.ShareVersion = Math.Abs(schedule.ShareVersion) + 1;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return SharePath(schedule)!;
    }

    /// <summary>Stops sharing a schedule: its link stops working at once.</summary>
    public async Task StopSharingAsync(Guid userId, Guid scheduleId, CancellationToken cancellationToken = default)
    {
        await using var db = await MemberDbAsync(userId, cancellationToken).ConfigureAwait(false);
        var schedule = await FindAsync(db, scheduleId, cancellationToken).ConfigureAwait(false);
        schedule.ShareVersion = -Math.Abs(schedule.ShareVersion);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The schedule a share link shows; null for a wrong, old or stopped link, or a deleted schedule.</summary>
    public async Task<SharedSchedule?> GetSharedAsync(Guid scheduleId, string? token, CancellationToken cancellationToken = default)
    {
        await using var db = portal.Unscoped();
        var schedule = await db.Schedules.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(s => s.Id == scheduleId && s.DeletedAt == null, cancellationToken).ConfigureAwait(false);
        if (schedule is null || !keys.IsLinkToken(token, SchedulePurpose, schedule.Id, schedule.ShareVersion))
        {
            return null;
        }

        var organisation = await db.Organisations.AsNoTracking().SingleAsync(o => o.Id == schedule.OrganisationId, cancellationToken).ConfigureAwait(false);
        return !organisation.IsOpen
            ? null
            : new SharedSchedule(schedule.Date, schedule.Title, organisation.Name, organisation.Language, ScheduleFile.ItemsFromJson(schedule.ItemsJson, p => p));
    }

    /// <summary>A schedule of the member's own organisation, as the shared page gets it: for the booklet to print.</summary>
    public async Task<SharedSchedule> GetForMemberAsync(Guid userId, Guid scheduleId, CancellationToken cancellationToken = default)
    {
        var (db, user) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            var schedule = await db.Schedules.AsNoTracking().SingleOrDefaultAsync(s => s.Id == scheduleId && s.DeletedAt == null, cancellationToken).ConfigureAwait(false)
                           ?? throw PortalException.NotFound();
            return new SharedSchedule(schedule.Date, schedule.Title, user.Organisation!.Name, user.Organisation.Language, ScheduleFile.ItemsFromJson(schedule.ItemsJson, p => p));
        }
    }

    /// <summary>The path of the organisation's calendar feed, or null when it is off.</summary>
    public async Task<string?> CalendarLinkAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var (db, user) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            return CalendarPath(user.Organisation!);
        }
    }

    /// <summary>Turns the calendar feed on with a new link (the old one stops working), or off. Owners only.</summary>
    public async Task<string?> SetCalendarAsync(Guid userId, bool on, CancellationToken cancellationToken = default)
    {
        var (db, user) = await portal.OpenForMemberAsync(userId, ownerOnly: true, cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            var organisation = await db.Organisations.SingleAsync(o => o.Id == user.OrganisationId, cancellationToken).ConfigureAwait(false);
            organisation.CalendarVersion = on ? Math.Abs(organisation.CalendarVersion) + 1 : -Math.Abs(organisation.CalendarVersion);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return CalendarPath(organisation);
        }
    }

    /// <summary>How far back the calendar feed reaches.</summary>
    public static readonly TimeSpan CalendarPast = TimeSpan.FromDays(60);

    /// <summary>
    /// The calendar feed (iCalendar) of an organisation: an all-day event per schedule from two months ago on, with
    /// its items and a link to it on <paramref name="portalBase"/>. Null for a wrong, old or stopped link.
    /// </summary>
    public async Task<string?> CalendarAsync(Guid organisationId, string? token, Uri portalBase, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(portalBase);
        Organisation? organisation;
        await using (var unscoped = portal.Unscoped())
        {
            organisation = await unscoped.Organisations.AsNoTracking().SingleOrDefaultAsync(o => o.Id == organisationId, cancellationToken).ConfigureAwait(false);
        }

        if (organisation is not { IsOpen: true }
            || !keys.IsLinkToken(token, CalendarPurpose, organisation.Id, organisation.CalendarVersion))
        {
            return null;
        }

        await using var db = portal.For(organisationId);
        var from = DateOnly.FromDateTime((portal.Now - CalendarPast).UtcDateTime);
        var schedules = await db.Schedules.AsNoTracking().Where(s => s.Date >= from).OrderBy(s => s.Date).Take(1000)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var language = organisation.Language;
        var events = schedules.Select(s => new IcsCalendar.CalendarEvent(
            s.Id, s.Date, s.Title,
            string.Join('\n', ScheduleFile.ItemsFromJson(s.ItemsJson, p => p).Select((item, i) => $"{i + 1}. {item.Title}")),
            new Uri(portalBase, $"schedules/{s.Id}"), s.Modified, s.Status == ScheduleStatus.Final));
        return IcsCalendar.Write(PortalText.FIn(language, "Services of {0}", organisation.Name), portal.Now, events);
    }

    private string? SharePath(PortalSchedule schedule) => schedule.ShareVersion > 0
        ? $"share/{schedule.Id}/{keys.LinkToken(SchedulePurpose, schedule.Id, schedule.ShareVersion)}"
        : null;

    private string? CalendarPath(Organisation organisation) => organisation.CalendarVersion > 0
        ? $"calendar/{organisation.Id}/{keys.LinkToken(CalendarPurpose, organisation.Id, organisation.CalendarVersion)}.ics"
        : null;

    private async Task<PortalDbContext> MemberDbAsync(Guid userId, CancellationToken cancellationToken) =>
        (await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false)).Db;

    private static async Task<PortalSchedule> FindAsync(PortalDbContext db, Guid scheduleId, CancellationToken cancellationToken) =>
        await db.Schedules.SingleOrDefaultAsync(s => s.Id == scheduleId, cancellationToken).ConfigureAwait(false) ?? throw PortalException.NotFound();
}

/// <summary>Writes iCalendar (RFC 5545) text: escaped values, lines folded at 75 bytes, CRLF line ends.</summary>
public static class IcsCalendar
{
    /// <summary>One all-day event.</summary>
    public sealed record CalendarEvent(Guid Id, DateOnly Date, string Title, string Description, Uri Link, DateTimeOffset Modified, bool Confirmed);

    public static string Write(string name, DateTimeOffset now, IEnumerable<CalendarEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        var text = new StringBuilder();
        Line(text, "BEGIN:VCALENDAR");
        Line(text, "VERSION:2.0");
        Line(text, "PRODID:-//Cantibeam//Cantibeam Portal//EN");
        Line(text, "CALSCALE:GREGORIAN");
        Line(text, "METHOD:PUBLISH");
        Line(text, "X-WR-CALNAME:" + Escape(name));
        Line(text, "REFRESH-INTERVAL;VALUE=DURATION:PT1H");
        foreach (var e in events)
        {
            Line(text, "BEGIN:VEVENT");
            Line(text, $"UID:{e.Id:N}@cantibeam");
            Line(text, "DTSTAMP:" + Stamp(now));
            Line(text, "LAST-MODIFIED:" + Stamp(e.Modified));
            Line(text, "DTSTART;VALUE=DATE:" + e.Date.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
            Line(text, "DTEND;VALUE=DATE:" + e.Date.AddDays(1).ToString("yyyyMMdd", CultureInfo.InvariantCulture));
            Line(text, "SUMMARY:" + Escape(e.Title));
            Line(text, "DESCRIPTION:" + Escape(e.Description));
            Line(text, "URL:" + e.Link.AbsoluteUri);
            Line(text, "STATUS:" + (e.Confirmed ? "CONFIRMED" : "TENTATIVE"));
            Line(text, "TRANSP:TRANSPARENT");
            Line(text, "END:VEVENT");
        }

        Line(text, "END:VCALENDAR");
        return text.ToString();
    }

    internal static string Escape(string value) => value
        .Replace("\\", "\\\\", StringComparison.Ordinal).Replace(";", "\\;", StringComparison.Ordinal)
        .Replace(",", "\\,", StringComparison.Ordinal).Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);

    private static string Stamp(DateTimeOffset at) => at.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    // Folds a content line into pieces of at most 75 bytes (UTF-8), never splitting a character.
    private static void Line(StringBuilder text, string line)
    {
        var bytes = 0;
        var limit = 75;
        foreach (var rune in line.EnumerateRunes())
        {
            var size = rune.Utf8SequenceLength;
            if (bytes + size > limit)
            {
                text.Append("\r\n ");
                bytes = 0;
                limit = 74; // A folded line starts with a space.
            }

            text.Append(rune.ToString());
            bytes += size;
        }

        text.Append("\r\n");
    }
}
