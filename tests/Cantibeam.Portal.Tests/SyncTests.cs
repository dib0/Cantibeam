using System.Security.Cryptography;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Library;
using Cantibeam.Portal.Services.Storage;
using Cantibeam.Sync.Contracts;

namespace Cantibeam.Portal.Tests;

public sealed class SyncTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static SongDto Song(Guid id, string title, DateTimeOffset modified) => new() { SyncId = id, Title = title, Lyrics = "la la", Modified = modified };

    [Fact]
    public async Task Songs_flow_between_two_apps_through_the_portal()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var (first, _) = await portal.LinkAppAsync(owner, "First");
        var (second, _) = await portal.LinkAppAsync(owner, "Second");
        var id = Guid.NewGuid();
        var now = portal.Portal.Now;

        var sent = await portal.Sync.SyncSongsAsync(first, new SongSyncRequest(0, [Song(id, "Holy, Holy, Holy", now)], []), Ct);
        // Its own change does not come back.
        Assert.Empty(sent.Changed);
        Assert.True(sent.Cursor > 0);

        var received = await portal.Sync.SyncSongsAsync(second, new SongSyncRequest(0, [], []), Ct);
        Assert.Equal("Holy, Holy, Holy", Assert.Single(received.Changed).Title);
        Assert.False(received.More);

        // An older edit loses; a newer one wins.
        await portal.Sync.SyncSongsAsync(second, new SongSyncRequest(received.Cursor, [Song(id, "Older", now.AddMinutes(-1))], []), Ct);
        Assert.Equal("Holy, Holy, Holy", (await portal.Songs.GetAsync(owner.Id, id, Ct)).Title);
        var newer = await portal.Sync.SyncSongsAsync(second, new SongSyncRequest(received.Cursor, [Song(id, "Newer", now.AddMinutes(1))], []), Ct);
        Assert.Equal("Newer", (await portal.Songs.GetAsync(owner.Id, id, Ct)).Title);

        var update = await portal.Sync.SyncSongsAsync(first, new SongSyncRequest(sent.Cursor, [], []), Ct);
        Assert.Equal("Newer", Assert.Single(update.Changed).Title);

        // A deletion reaches the other app as a deletion.
        await portal.Sync.SyncSongsAsync(first, new SongSyncRequest(update.Cursor, [], [new SongDeletionDto(id, now.AddMinutes(2))]), Ct);
        var deleted = await portal.Sync.SyncSongsAsync(second, new SongSyncRequest(newer.Cursor, [], []), Ct);
        Assert.Equal(id, Assert.Single(deleted.Deleted).SyncId);
        Assert.Empty(deleted.Changed);
        Assert.Empty(await portal.Songs.SearchAsync(owner.Id, null, Ct));

        // A deletion older than the last change is ignored, and empty ids are skipped.
        var revived = Guid.NewGuid();
        await portal.Sync.SyncSongsAsync(first, new SongSyncRequest(0, [Song(revived, "Kept", now.AddMinutes(5)), Song(Guid.Empty, "No id", now)], [new SongDeletionDto(revived, now)]), Ct);
        Assert.Single(await portal.Songs.SearchAsync(owner.Id, null, Ct));
    }

    [Fact]
    public async Task Songs_edited_on_the_portal_reach_the_apps()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var (app, _) = await portal.LinkAppAsync(owner);
        var id = await portal.Songs.SaveAsync(owner.Id, new Song { Title = "From the web", Translations = { ["Deutsch"] = "Vom Netz" } }, Ct);
        var dto = Assert.Single((await portal.Sync.SyncSongsAsync(app, new SongSyncRequest(0, [], []), Ct)).Changed);
        Assert.Equal(id, dto.SyncId);
        Assert.Equal("Vom Netz", dto.ToSong().Translations["Deutsch"]);
    }

    [Fact]
    public async Task Large_libraries_come_in_pages()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var (first, _) = await portal.LinkAppAsync(owner, "First");
        var (second, _) = await portal.LinkAppAsync(owner, "Second");
        var now = portal.Portal.Now;
        var songs = Enumerable.Range(0, SyncApi.PageSize + 20).Select(i => Song(Guid.NewGuid(), "Song " + i, now)).ToList();
        await portal.Sync.SyncSongsAsync(first, new SongSyncRequest(0, songs[..SyncApi.PageSize], []), Ct);
        await portal.Sync.SyncSongsAsync(first, new SongSyncRequest(0, songs[SyncApi.PageSize..], []), Ct);

        var page = await portal.Sync.SyncSongsAsync(second, new SongSyncRequest(0, [], []), Ct);
        Assert.True(page.More);
        Assert.Equal(SyncApi.PageSize, page.Changed.Count);
        var rest = await portal.Sync.SyncSongsAsync(second, new SongSyncRequest(page.Cursor, [], []), Ct);
        Assert.False(rest.More);
        Assert.Equal(20, rest.Changed.Count);
    }

    [Fact]
    public async Task The_same_song_id_in_two_organisations_is_two_songs()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var stranger = await portal.RegisterAsync("other@example.org", "Other");
        var (ours, _) = await portal.LinkAppAsync(owner);
        var (theirs, _) = await portal.LinkAppAsync(stranger);
        var id = Guid.NewGuid();
        await portal.Sync.SyncSongsAsync(ours, new SongSyncRequest(0, [Song(id, "Ours", portal.Portal.Now)], []), Ct);
        await portal.Sync.SyncSongsAsync(theirs, new SongSyncRequest(0, [Song(id, "Theirs", portal.Portal.Now.AddMinutes(1))], []), Ct);
        Assert.Equal("Ours", (await portal.Songs.GetAsync(owner.Id, id, Ct)).Title);
        Assert.Equal("Theirs", (await portal.Songs.GetAsync(stranger.Id, id, Ct)).Title);
    }

    [Fact]
    public async Task Uses_are_stored_once_and_shared_with_the_other_apps()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var (first, _) = await portal.LinkAppAsync(owner, "First");
        var (second, _) = await portal.LinkAppAsync(owner, "Second");
        var sunday = new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);
        var use = new SongUseDto(Guid.NewGuid(), null, "Amazing Grace", "John Newton", "22025", "PD", sunday);

        var sent = await portal.Sync.SyncUsageAsync(first, new UsageSyncRequest(0, [use, use]), Ct);
        Assert.Empty(sent.Uses);
        await portal.Sync.SyncUsageAsync(second, new UsageSyncRequest(0, [use]), Ct);
        var received = await portal.Sync.SyncUsageAsync(second, new UsageSyncRequest(0, []), Ct);
        Assert.Equal(use.SyncId, Assert.Single(received.Uses).SyncId);

        var report = await portal.Library.UsageAsync(owner.Id, sunday.AddDays(-1), sunday.AddDays(1), Ct);
        Assert.Equal(1, Assert.Single(report).Times);
        var csv = await portal.Library.UsageCsvAsync(owner.Id, sunday.AddDays(-1), sunday.AddDays(1), Ct);
        Assert.Equal([0xEF, 0xBB, 0xBF], csv[..3]);
        Assert.Contains("22025", System.Text.Encoding.UTF8.GetString(csv), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Library_files_are_stored_listed_replaced_and_deleted_with_a_tombstone()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var org = owner.OrganisationId;
        var content = RandomNumberGenerator.GetBytes(1000);
        var entry = await portal.Sync.PutFileAsync(org, LibraryFileKind.Bible, "kjv.xml", new MemoryStream(content), portal.Portal.Now.AddDays(-1), Ct);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(content)), entry.Sha256);
        Assert.Equal(portal.Portal.Now.AddDays(-1), entry.Modified);

        var opened = await portal.Sync.OpenFileAsync(org, LibraryFileKind.Bible, "kjv.xml", Ct);
        await using (var stream = opened!.Value.Content)
        {
            var bytes = new MemoryStream();
            await stream.CopyToAsync(bytes, Ct);
            Assert.Equal(content, bytes.ToArray());
        }

        // A time in the future is not believed.
        var replaced = await portal.Sync.PutFileAsync(org, LibraryFileKind.Bible, "kjv.xml", new MemoryStream([1, 2]), portal.Portal.Now.AddDays(1), Ct);
        Assert.Equal(2, replaced.Size);
        Assert.Equal(portal.Portal.Now, replaced.Modified);
        var files = Path.Combine(portal.DataDirectory, "organisations", org.ToString("N"), "files");
        Assert.Single(Directory.GetFiles(files));

        Assert.True(await portal.Sync.DeleteFileAsync(org, LibraryFileKind.Bible, "kjv.xml", Ct));
        Assert.False(await portal.Sync.DeleteFileAsync(org, LibraryFileKind.Bible, "kjv.xml", Ct));
        Assert.True(Assert.Single(await portal.Sync.ListFilesAsync(org, LibraryFileKind.Bible, Ct)).Deleted);
        Assert.Null(await portal.Sync.OpenFileAsync(org, LibraryFileKind.Bible, "kjv.xml", Ct));
        Assert.Empty(Directory.GetFiles(files));
        Assert.Empty(await portal.Library.ListFilesAsync(owner.Id, LibraryFileKind.Bible, Ct));
    }

    [Theory]
    [InlineData(LibraryFileKind.Bible, "../escape.xml")]
    [InlineData(LibraryFileKind.Bible, "images/x.png")]
    [InlineData(LibraryFileKind.Media, "x.png")]
    [InlineData(LibraryFileKind.Media, "audio/x.mp3")]
    [InlineData(LibraryFileKind.Media, "images/..")]
    public async Task Unsafe_library_names_are_refused(LibraryFileKind kind, string name)
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        await Assert.ThrowsAsync<PortalException>(() => portal.Sync.PutFileAsync(owner.OrganisationId, kind, name, new MemoryStream([1]), null, Ct));
        Assert.Null(await portal.Sync.OpenFileAsync(owner.OrganisationId, kind, name, Ct));
        Assert.False(await portal.Sync.DeleteFileAsync(owner.OrganisationId, kind, name, Ct));
    }

    [Fact]
    public async Task Members_manage_the_library_on_the_portal()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner);
        Assert.Equal("images/cross.png", (await portal.Library.UploadAsync(member.Id, LibraryFileKind.Media, @"C:\pics\cross.png", new MemoryStream([1]), Ct)).Name);
        Assert.Equal("videos/intro.mp4", (await portal.Library.UploadAsync(member.Id, LibraryFileKind.Media, "intro.mp4", new MemoryStream([1]), Ct)).Name);
        await Assert.ThrowsAsync<PortalException>(() => portal.Library.UploadAsync(member.Id, LibraryFileKind.Media, "song.mp3", new MemoryStream([1]), Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Library.UploadAsync(member.Id, LibraryFileKind.Bible, "CON.xml", new MemoryStream([1]), Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Library.UploadAsync(member.Id, (LibraryFileKind)9, "x", new MemoryStream([1]), Ct));
        Assert.Equal(2, (await portal.Library.ListFilesAsync(owner.Id, LibraryFileKind.Media, Ct)).Count);
        Assert.NotNull(await portal.Library.OpenAsync(owner.Id, LibraryFileKind.Media, "images/cross.png", Ct));
        await portal.Library.DeleteAsync(owner.Id, LibraryFileKind.Media, "images/cross.png", Ct);
        await Assert.ThrowsAsync<PortalException>(() => portal.Library.DeleteAsync(owner.Id, LibraryFileKind.Media, "images/cross.png", Ct));
    }

    [Fact]
    public async Task Apps_see_final_schedules_and_can_send_one_as_a_draft()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var (app, _) = await portal.LinkAppAsync(owner);
        var sunday = new DateOnly(2026, 12, 13);
        await portal.Schedules.CreateAsync(owner.Id, sunday, "Draft", cancellationToken: Ct);
        var final = await portal.Schedules.CreateAsync(owner.Id, sunday, "Final", ScheduleStatus.Final, Ct);

        Assert.Equal("Final", Assert.Single(await portal.Sync.ListSchedulesAsync(app, sunday, sunday, false, Ct)).Title);
        Assert.Equal(2, (await portal.Sync.ListSchedulesAsync(app, sunday, sunday, true, Ct)).Count);
        await Assert.ThrowsAsync<PortalException>(() => portal.Sync.ListSchedulesAsync(app, sunday, sunday.AddDays(-1), false, Ct));

        using var package = new MemoryStream();
        Assert.EndsWith(".cbschedule", await portal.Sync.WriteSchedulePackageAsync(app, final, package, Ct), StringComparison.Ordinal);

        // A local schedule, with a picture inside and one only on the sender's disk.
        var local = new Schedule();
        var picture = Path.Combine(portal.DataDirectory, "local.png");
        await File.WriteAllBytesAsync(picture, [9, 9], Ct);
        local.Items.Add(new ImageItem(picture) { FileName = "local.png" });
        local.Items.Add(new TextItem("Welcome", "Hello"));

        // Announcements keep their text when their background stayed behind on the sender's disk.
        var sunrise = Path.Combine(portal.DataDirectory, "sunrise.jpg");
        await File.WriteAllBytesAsync(sunrise, [7, 7], Ct);
        local.Items.Add(new TextItem("Notices", "Coffee") { BackgroundPath = sunrise, BackgroundName = "sunrise.jpg" });
        local.Items.Add(new TextItem("Prayer", "Let us pray") { BackgroundPath = Path.Combine(portal.DataDirectory, "absent.mp4") });
        var path = Path.Combine(portal.DataDirectory, "local" + ScheduleFile.Extension);
        await ScheduleFile.SaveAsync(local, path, embedMedia: true, Ct);
        await using (var upload = File.OpenRead(path))
        {
            var id = await portal.Sync.UploadScheduleAsync(app, upload, sunday.AddDays(7), "From the app", Ct);
            var detail = await portal.Schedules.GetAsync(owner.Id, id, Ct);
            Assert.Equal((ScheduleStatus.Draft, 4), (detail.Status, detail.Items.Count));
            Assert.Equal(["local.png", "sunrise.jpg"], detail.Files.Select(f => f.FileName).Order(StringComparer.Ordinal));
            var notices = Assert.IsType<TextItem>(detail.Items[2]);
            Assert.NotNull(OrganisationFiles.FileIdOf(notices.BackgroundPath!));
            Assert.Equal("sunrise.jpg", notices.BackgroundName);
            var prayer = Assert.IsType<TextItem>(detail.Items[3]);
            Assert.Equal(("Let us pray", null, null), (prayer.Text, prayer.BackgroundPath, prayer.BackgroundName));
        }

        await Assert.ThrowsAsync<PortalException>(() => portal.Sync.UploadScheduleAsync(app, new MemoryStream([1, 2, 3]), sunday, "Junk", Ct));
    }

    [Fact]
    public async Task Apps_save_changes_over_a_schedule_unless_it_changed_on_the_portal()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner);
        var (app, _) = await portal.LinkAppAsync(owner);
        var sunday = new DateOnly(2026, 12, 20);
        var id = await portal.Schedules.CreateAsync(owner.Id, sunday, "Morning", ScheduleStatus.Final, Ct);

        // The app opens it, with a picture added, and saves it back.
        async Task<string> PackageAsync(string name, params ScheduleItem[] items)
        {
            var local = new Schedule();
            foreach (var item in items)
            {
                local.Items.Add(item);
            }

            var path = Path.Combine(portal.DataDirectory, name + ScheduleFile.Extension);
            await ScheduleFile.SaveAsync(local, path, embedMedia: true, Ct);
            return path;
        }

        var picture = Path.Combine(portal.DataDirectory, "cross.png");
        await File.WriteAllBytesAsync(picture, [1, 2], Ct);
        var version = Assert.Single(await portal.Sync.ListSchedulesAsync(app, sunday, sunday, false, Ct)).Version;
        var first = await PackageAsync("first", new TextItem("Welcome", "Hello"), new ImageItem(picture) { FileName = "cross.png" });
        ScheduleSummaryDto saved;
        // The schedule is ready: it is not saved over until the app's user agreed that it becomes a draft again.
        await using (var upload = File.OpenRead(first))
        {
            var ready = await Assert.ThrowsAsync<PortalException>(() => portal.Sync.ReplaceScheduleAsync(app, id, version, upload, cancellationToken: Ct));
            Assert.Equal((PortalErrorKind.Invalid, Cantibeam.Portal.Services.Planning.ScheduleService.ReadyOnPortal), (ready.Kind, ready.Message));
        }

        Assert.Empty((await portal.Schedules.GetAsync(owner.Id, id, Ct)).Items);
        await using (var upload = File.OpenRead(first))
        {
            saved = await portal.Sync.ReplaceScheduleAsync(app, id, version, upload, reopen: true, Ct);
        }

        Assert.Equal((id, sunday, "Morning", ScheduleStatus.Draft, 2, version + 1), (saved.Id, saved.Date, saved.Title, saved.Status, saved.ItemCount, saved.Version));
        var detail = await portal.Schedules.GetAsync(owner.Id, id, Ct);
        Assert.Equal(["Welcome", "cross.png"], detail.Items.Select(i => i.Title));
        Assert.Equal("cross.png", Assert.Single(detail.Files).FileName);

        // Saving again replaces the items; the picture no item uses any more goes.
        var second = await PackageAsync("second", new TextItem("Notices", "Coffee"));
        await using (var upload = File.OpenRead(second))
        {
            saved = await portal.Sync.ReplaceScheduleAsync(app, id, saved.Version, upload, cancellationToken: Ct);
        }

        detail = await portal.Schedules.GetAsync(owner.Id, id, Ct);
        Assert.Equal(["Notices"], detail.Items.Select(i => i.Title));
        Assert.Empty(detail.Files);

        // An older version, or someone editing it on the portal, is refused, and nothing changes.
        await using (var upload = File.OpenRead(first))
        {
            Assert.Equal(PortalErrorKind.Conflict, (await Assert.ThrowsAsync<PortalException>(() => portal.Sync.ReplaceScheduleAsync(app, id, version, upload, cancellationToken: Ct))).Kind);
        }

        Assert.True((await portal.Schedules.AcquireLockAsync(member.Id, id, Ct)).Acquired);
        await using (var upload = File.OpenRead(first))
        {
            Assert.Equal(PortalErrorKind.Conflict, (await Assert.ThrowsAsync<PortalException>(() => portal.Sync.ReplaceScheduleAsync(app, id, saved.Version, upload, cancellationToken: Ct))).Kind);
        }

        await portal.Schedules.ReleaseLockAsync(member.Id, id, Ct);
        Assert.Equal(["Notices"], (await portal.Schedules.GetAsync(owner.Id, id, Ct)).Items.Select(i => i.Title));
        await Assert.ThrowsAsync<PortalException>(() => portal.Sync.ReplaceScheduleAsync(app, id, saved.Version, new MemoryStream([1, 2, 3]), cancellationToken: Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Sync.ReplaceScheduleAsync(app, Guid.NewGuid(), 0, new MemoryStream([1]), cancellationToken: Ct));

        // Someone only looked at it in the editor (the lock came and went): what the app has is still the latest.
        Assert.Equal(saved.Version, Assert.Single(await portal.Sync.ListSchedulesAsync(app, sunday, sunday, true, Ct)).Version);
        await using (var upload = File.OpenRead(second))
        {
            Assert.Equal(saved.Version + 1, (await portal.Sync.ReplaceScheduleAsync(app, id, saved.Version, upload, cancellationToken: Ct)).Version);
        }

        Assert.Empty((await portal.Schedules.GetAsync(owner.Id, id, Ct)).Files);
    }

    [Fact]
    public async Task Retention_removes_old_schedules_tombstones_and_expired_tokens()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        await portal.LinkAppAsync(owner);
        await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 10, 1), "Old", cancellationToken: Ct);
        var song = await portal.Songs.SaveAsync(owner.Id, new Song { Title = "Gone" }, Ct);
        await portal.Songs.DeleteAsync(owner.Id, song, Ct);
        portal.Clock.Advance(TimeSpan.FromDays(100));
        var (schedules, organisations, tokens, unconfirmed) = await portal.Get<RetentionJob>().RunOnceAsync(Ct);
        Assert.Equal((1, 0, 0), (schedules, organisations, unconfirmed));
        Assert.True(tokens >= 1);
    }
}
