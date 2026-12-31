using System.Net;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Planning;
using Cantibeam.Sync.Contracts;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace Cantibeam.Portal.Tests;

/// <summary>Links that work without signing in: a shared order of service, and the calendar feed.</summary>
public sealed class SharingTests
{
    private static readonly DateOnly Sunday = new(2026, 12, 13);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (Guid Id, string Token) Parts(string path)
    {
        var parts = path.Split('/');
        return (Guid.Parse(parts[1]), parts[2]);
    }

    [Fact]
    public async Task A_shared_schedule_is_read_by_its_link_until_the_link_changes_or_stops()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner);
        var id = await portal.Schedules.CreateAsync(owner.Id, Sunday, "Advent", cancellationToken: Ct);
        Assert.Null(await portal.Sharing.ShareLinkAsync(member.Id, id, Ct));

        var first = await portal.Sharing.ShareAsync(member.Id, id, Ct);
        Assert.StartsWith($"share/{id}/", first, StringComparison.Ordinal);
        Assert.Equal(first, await portal.Sharing.ShareLinkAsync(owner.Id, id, Ct));
        var (sharedId, token) = Parts(first);
        var shared = await portal.Sharing.GetSharedAsync(sharedId, token, Ct);
        Assert.Equal(("Advent", Sunday, "St. Example", "en"), (shared!.Title, shared.Date, shared.OrganisationName, shared.Language));

        Assert.Null(await portal.Sharing.GetSharedAsync(id, token + "x", Ct));
        Assert.Null(await portal.Sharing.GetSharedAsync(id, null, Ct));
        Assert.Null(await portal.Sharing.GetSharedAsync(Guid.NewGuid(), token, Ct));

        // A new link ends the old one.
        var second = await portal.Sharing.ShareAsync(owner.Id, id, Ct);
        Assert.NotEqual(first, second);
        Assert.Null(await portal.Sharing.GetSharedAsync(id, token, Ct));
        Assert.NotNull(await portal.Sharing.GetSharedAsync(id, Parts(second).Token, Ct));

        // Stopping ends it at once; sharing again never brings back an old link.
        await portal.Sharing.StopSharingAsync(owner.Id, id, Ct);
        Assert.Null(await portal.Sharing.ShareLinkAsync(owner.Id, id, Ct));
        Assert.Null(await portal.Sharing.GetSharedAsync(id, Parts(second).Token, Ct));
        var third = await portal.Sharing.ShareAsync(owner.Id, id, Ct);
        Assert.NotEqual(first, third);
        Assert.NotEqual(second, third);

        // A schedule in the trash is not shown, nor is a schedule of an organisation being deleted.
        await portal.Schedules.DeleteAsync(owner.Id, id, Ct);
        Assert.Null(await portal.Sharing.GetSharedAsync(id, Parts(third).Token, Ct));
        await portal.Schedules.RestoreAsync(owner.Id, id, Ct);
        Assert.NotNull(await portal.Sharing.GetSharedAsync(id, Parts(third).Token, Ct));
        await portal.Organisations.RequestDeletionAsync(owner.Id, Ct);
        Assert.Null(await portal.Sharing.GetSharedAsync(id, Parts(third).Token, Ct));
    }

    [Fact]
    public async Task Another_organisation_cannot_share_or_stop_sharing_a_schedule()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var stranger = await portal.RegisterAsync("stranger@example.org", "Other");
        var id = await portal.Schedules.CreateAsync(owner.Id, Sunday, "Advent", cancellationToken: Ct);
        await Assert.ThrowsAsync<PortalException>(() => portal.Sharing.ShareAsync(stranger.Id, id, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Sharing.StopSharingAsync(stranger.Id, id, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Sharing.ShareLinkAsync(stranger.Id, id, Ct));
    }

    [Fact]
    public async Task The_calendar_feed_is_turned_on_and_off_by_owners()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner);
        var id = await portal.Schedules.CreateAsync(owner.Id, Sunday, "Advent; with candles", ScheduleStatus.Final, Ct);
        await portal.Schedules.AcquireLockAsync(owner.Id, id, Ct);
        await portal.Schedules.SaveAsync(owner.Id, id, (await portal.Schedules.GetAsync(owner.Id, id, Ct)).Version, Sunday, "Advent; with candles",
            ScheduleStatus.Final, [new TextItem("Welcome", "Hi"), new SongItem(new Song { Title = "O come, O come" })], Ct);
        await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 9, 1), "Too long ago", cancellationToken: Ct);
        var portalBase = new Uri("https://portal.test/");

        Assert.Null(await portal.Sharing.CalendarLinkAsync(member.Id, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Sharing.SetCalendarAsync(member.Id, true, Ct));
        var link = await portal.Sharing.SetCalendarAsync(owner.Id, true, Ct);
        Assert.Equal(link, await portal.Sharing.CalendarLinkAsync(member.Id, Ct));
        var parts = link!.Split('/');
        var organisation = Guid.Parse(parts[1]);
        var token = parts[2][..^".ics".Length];

        var ics = await portal.Sharing.CalendarAsync(organisation, token, portalBase, Ct);
        Assert.NotNull(ics);
        Assert.StartsWith("BEGIN:VCALENDAR\r\n", ics, StringComparison.Ordinal);
        Assert.Contains("X-WR-CALNAME:Services of St. Example\r\n", ics, StringComparison.Ordinal);
        Assert.Contains("DTSTART;VALUE=DATE:20261213\r\n", ics, StringComparison.Ordinal);
        Assert.Contains("SUMMARY:Advent\\; with candles\r\n", ics, StringComparison.Ordinal);
        Assert.Contains("DESCRIPTION:1. Welcome\\n2. O come\\, O come\r\n", ics, StringComparison.Ordinal);
        Assert.Contains($"URL:https://portal.test/schedules/{id}\r\n", ics, StringComparison.Ordinal);
        Assert.Contains("STATUS:CONFIRMED", ics, StringComparison.Ordinal);
        Assert.DoesNotContain("Too long ago", ics, StringComparison.Ordinal);
        Assert.EndsWith("END:VCALENDAR\r\n", ics, StringComparison.Ordinal);

        Assert.Null(await portal.Sharing.CalendarAsync(organisation, token + "x", portalBase, Ct));
        Assert.Null(await portal.Sharing.CalendarAsync(Guid.NewGuid(), token, portalBase, Ct));

        // A new link ends the old one; turning it off ends it too, and on again gives a link never used before.
        var second = await portal.Sharing.SetCalendarAsync(owner.Id, true, Ct);
        Assert.Null(await portal.Sharing.CalendarAsync(organisation, token, portalBase, Ct));
        Assert.Null(await portal.Sharing.SetCalendarAsync(owner.Id, false, Ct));
        Assert.Null(await portal.Sharing.CalendarAsync(organisation, second!.Split('/')[2][..^4], portalBase, Ct));
        var third = await portal.Sharing.SetCalendarAsync(owner.Id, true, Ct);
        Assert.NotEqual(link, third);
        Assert.NotEqual(second, third);
    }

    [Fact]
    public void Calendar_lines_are_folded_at_75_bytes_without_splitting_characters()
    {
        var ics = IcsCalendar.Write("Test", DateTimeOffset.UnixEpoch,
            [new IcsCalendar.CalendarEvent(Guid.Empty, Sunday, new string('é', 60), "x", new Uri("https://portal.test/"), DateTimeOffset.UnixEpoch, false)]);
        var lines = ics.Split("\r\n");
        Assert.All(lines, l => Assert.True(System.Text.Encoding.UTF8.GetByteCount(l) <= 75, l));
        var summary = string.Concat(lines.SkipWhile(l => !l.StartsWith("SUMMARY:", StringComparison.Ordinal)).TakeWhile(l => l.StartsWith("SUMMARY:", StringComparison.Ordinal) || l.StartsWith(' '))
            .Select(l => l.StartsWith(' ') ? l[1..] : l));
        Assert.Equal("SUMMARY:" + new string('é', 60), summary);
        Assert.Contains("STATUS:TENTATIVE", ics, StringComparison.Ordinal);
        Assert.Equal("a\\\\b\\nc", IcsCalendar.Escape("a\\b\r\nc"));
    }

    [Fact]
    public async Task Links_work_over_http_without_signing_in()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        string share, calendar;
        Guid id;
        await using (var scope = web.Services.CreateAsyncScope())
        {
            var owner = (await scope.ServiceProvider.GetRequiredService<UserManager<PortalUser>>().FindByEmailAsync("olivia@example.org"))!;
            var schedules = scope.ServiceProvider.GetRequiredService<ScheduleService>();
            id = await schedules.CreateAsync(owner.Id, Sunday, "Advent", cancellationToken: Ct);
            await schedules.AcquireLockAsync(owner.Id, id, Ct);
            var song = new Song { Title = "Silent Night", Lyrics = "[Verse 1]\nC       G\nSilent night\nholy night" };
            await schedules.SaveAsync(owner.Id, id, (await schedules.GetAsync(owner.Id, id, Ct)).Version, Sunday, "Advent", ScheduleStatus.Draft, [new CountdownItem("Countdown", new CountdownSpec { Duration = TimeSpan.FromMinutes(5) }), new SongItem(song)], Ct);
            var sharing = scope.ServiceProvider.GetRequiredService<SharingService>();
            share = await sharing.ShareAsync(owner.Id, id, Ct);
            calendar = (await sharing.SetCalendarAsync(owner.Id, true, Ct))!;
        }

        var browser = web.NewBrowser(); // Not signed in.
        var (status, html) = await web.GetAsync("/" + share, browser);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("Silent night", html, StringComparison.Ordinal);
        Assert.DoesNotContain("chord-line", html, StringComparison.Ordinal);
        // For paper: the whole order first (shown only in print), then the texts with their place in the order; a
        // song starts a page, and an item with nothing to read is only in the order.
        var front = html[html.IndexOf("service-front print-only", StringComparison.Ordinal)..html.IndexOf("class=\"service-order\"", StringComparison.Ordinal)];
        Assert.Equal(2, front.Split("<li>").Length - 1);
        Assert.Contains("Silent Night", front, StringComparison.Ordinal);
        Assert.Contains("<li class=\"no-text\"><h2 data-number=\"1\">", html, StringComparison.Ordinal);
        Assert.Contains("<li class=\"is-song\"><h2 data-number=\"2\">", html, StringComparison.Ordinal);
        (status, html) = await web.GetAsync("/" + share + "?chords=true", browser);
        Assert.Contains("chord-line", html, StringComparison.Ordinal);

        // The same schedule as a file to print, with the link only; another kind of file or a wrong link gives nothing.
        Assert.Contains($"{share}/booklet.pdf?chords=true", html, StringComparison.Ordinal);
        Assert.Contains($"{share}/booklet.docx?chords=true", html, StringComparison.Ordinal);
        using (var pdf = await browser.GetAsync(new Uri($"/{share}/booklet.pdf?chords=true", UriKind.Relative), Ct))
        {
            Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
            Assert.Equal("application/pdf", pdf.Content.Headers.ContentType!.MediaType);
            Assert.Equal("2026-12-13 Advent.pdf", pdf.Content.Headers.ContentDisposition!.FileNameStar);
            Assert.StartsWith("%PDF-1.4", System.Text.Encoding.Latin1.GetString(await pdf.Content.ReadAsByteArrayAsync(Ct)), StringComparison.Ordinal);
        }

        using (var word = await browser.GetAsync(new Uri($"/{share}/booklet.docx", UriKind.Relative), Ct))
        {
            Assert.Equal(HttpStatusCode.OK, word.StatusCode);
            Assert.Equal("application/vnd.openxmlformats-officedocument.wordprocessingml.document", word.Content.Headers.ContentType!.MediaType);
            using var zip = new System.IO.Compression.ZipArchive(await word.Content.ReadAsStreamAsync(Ct));
            using var reader = new StreamReader(zip.GetEntry("word/document.xml")!.Open());
            Assert.Contains("Silent night", await reader.ReadToEndAsync(Ct), StringComparison.Ordinal);
        }

        using (var other = await browser.GetAsync(new Uri($"/{share}/booklet.exe", UriKind.Relative), Ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        }

        using (var refused = await browser.GetAsync(new Uri($"/share/{id}/wrong/booklet.pdf", UriKind.Relative), Ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        }

        // A member gets it from the schedule's own page; without signing in that download is not given.
        using (var mine = await web.Client.GetAsync(new Uri($"/download/schedule/{id}/booklet.docx?chords=true", UriKind.Relative), Ct))
        {
            Assert.Equal(HttpStatusCode.OK, mine.StatusCode);
            Assert.Equal("2026-12-13 Advent.docx", mine.Content.Headers.ContentDisposition!.FileNameStar);
        }

        using (var anonymous = await browser.GetAsync(new Uri($"/download/schedule/{id}/booklet.pdf", UriKind.Relative), Ct))
        {
            Assert.NotEqual(HttpStatusCode.OK, anonymous.StatusCode);
        }

        (status, html) = await web.GetAsync($"/share/{id}/wrong", browser);
        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Contains("This link does not work (any more)", html, StringComparison.Ordinal);

        using var feed = await browser.GetAsync(new Uri("/" + calendar, UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.OK, feed.StatusCode);
        Assert.Equal("text/calendar", feed.Content.Headers.ContentType!.MediaType);
        Assert.Contains("SUMMARY:Advent", await feed.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        using var wrong = await browser.GetAsync(new Uri($"/calendar/{Guid.NewGuid()}/nope.ics", UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.NotFound, wrong.StatusCode);
    }
}
