using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Storage;
using Cantibeam.Sync.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Cantibeam.Portal.Tests;

public sealed class ScheduleTests
{
    private static readonly DateOnly Sunday = new(2026, 12, 13);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Members_plan_a_schedule_while_others_can_only_read_it()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner);
        var id = await portal.Schedules.CreateAsync(member.Id, Sunday, "Third Sunday of Advent", cancellationToken: Ct);

        var listed = Assert.Single(await portal.Schedules.ListAsync(owner.Id, Sunday, Sunday, Ct));
        Assert.Equal((ScheduleStatus.Draft, 0, (string?)null), (listed.Status, listed.ItemCount, listed.LockedBy));

        var lockResult = await portal.Schedules.AcquireLockAsync(member.Id, id, Ct);
        Assert.True(lockResult.Acquired);
        var refused = await portal.Schedules.AcquireLockAsync(owner.Id, id, Ct);
        Assert.False(refused.Acquired);
        Assert.Equal("Mark Member", refused.HolderName);
        Assert.Equal("Mark Member", (await portal.Schedules.ListAsync(owner.Id, null, null, Ct))[0].LockedBy);
        Assert.Equal("Mark Member", (await portal.Schedules.GetAsync(owner.Id, id, Ct)).LockedBy);

        var detail = await portal.Schedules.GetAsync(member.Id, id, Ct);
        Assert.True(detail.LockedByMe);
        var items = new ScheduleItem[] { new SongItem(new Song { Title = "O Come, O Come", Lyrics = "O come" }), new TextItem("Welcome", "Coffee after") };
        var version = await portal.Schedules.SaveAsync(member.Id, id, detail.Version, Sunday, "Advent 3", ScheduleStatus.Final, items, Ct);

        await Assert.ThrowsAsync<PortalException>(() => portal.Schedules.SaveAsync(owner.Id, id, version, Sunday, "Mine", ScheduleStatus.Final, items, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Schedules.SetStatusAsync(owner.Id, id, ScheduleStatus.Draft, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Schedules.DeleteAsync(owner.Id, id, Ct));

        await portal.Schedules.ReleaseLockAsync(member.Id, id, Ct);
        var read = await portal.Schedules.GetAsync(owner.Id, id, Ct);
        Assert.Equal(("Advent 3", ScheduleStatus.Final, "Mark Member"), (read.Title, read.Status, read.ModifiedBy));
        Assert.Equal(["O Come, O Come", "Welcome"], read.Items.Select(i => i.Title));
        Assert.Null(read.LockedBy);
        Assert.Equal(2, (await portal.Schedules.ListAsync(owner.Id, null, null, Ct))[0].ItemCount);
    }

    [Fact]
    public async Task A_lock_runs_out_when_not_renewed_and_saving_needs_the_latest_version()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner);
        var id = await portal.Schedules.CreateAsync(owner.Id, Sunday, "Service", cancellationToken: Ct);
        await portal.Schedules.AcquireLockAsync(owner.Id, id, Ct);
        var stale = (await portal.Schedules.GetAsync(owner.Id, id, Ct)).Version;
        portal.Clock.Advance(PortalSchedule.LockLifetime + TimeSpan.FromSeconds(1));

        Assert.True((await portal.Schedules.AcquireLockAsync(member.Id, id, Ct)).Acquired);
        var current = (await portal.Schedules.GetAsync(member.Id, id, Ct)).Version;
        await portal.Schedules.SaveAsync(member.Id, id, current, Sunday, "Changed", ScheduleStatus.Draft, [], Ct);
        await portal.Schedules.ReleaseLockAsync(member.Id, id, Ct);

        Assert.True((await portal.Schedules.AcquireLockAsync(owner.Id, id, Ct)).Acquired);
        var conflict = await Assert.ThrowsAsync<PortalException>(() => portal.Schedules.SaveAsync(owner.Id, id, stale, Sunday, "Old", ScheduleStatus.Draft, [], Ct));
        Assert.Equal(PortalErrorKind.Conflict, conflict.Kind);
    }

    [Fact]
    public async Task Bad_saves_are_refused()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var id = await portal.Schedules.CreateAsync(owner.Id, Sunday, "Service", cancellationToken: Ct);
        await portal.Schedules.AcquireLockAsync(owner.Id, id, Ct);
        var version = (await portal.Schedules.GetAsync(owner.Id, id, Ct)).Version;

        await Assert.ThrowsAsync<PortalException>(() => portal.Schedules.SaveAsync(owner.Id, id, version, Sunday, " ", ScheduleStatus.Draft, [], Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Schedules.SaveAsync(owner.Id, id, version, Sunday, "T", (ScheduleStatus)9, [], Ct));
        var tooMany = Enumerable.Range(0, 301).Select(i => (ScheduleItem)new TextItem("T", "x")).ToList();
        await Assert.ThrowsAsync<PortalException>(() => portal.Schedules.SaveAsync(owner.Id, id, version, Sunday, "T", ScheduleStatus.Draft, tooMany, Ct));
        // A path on the server's disk, or another schedule's file, is never accepted.
        await Assert.ThrowsAsync<PortalException>(() => portal.Schedules.SaveAsync(owner.Id, id, version, Sunday, "T", ScheduleStatus.Draft, [new ImageItem("/etc/passwd")], Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Schedules.SaveAsync(owner.Id, id, version, Sunday, "T", ScheduleStatus.Draft, [new ImageItem("portal-file:" + Guid.NewGuid().ToString("N") + ".png")], Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Schedules.SetStatusAsync(owner.Id, id, (ScheduleStatus)9, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Schedules.CreateAsync(owner.Id, Sunday, string.Empty, cancellationToken: Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Schedules.GetAsync(owner.Id, Guid.NewGuid(), Ct));
    }

    [Fact]
    public async Task Media_are_stored_encrypted_exported_in_the_package_and_removed_when_no_longer_used()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var id = await portal.Schedules.CreateAsync(owner.Id, Sunday, "Service", cancellationToken: Ct);
        await Assert.ThrowsAsync<PortalException>(() => portal.Schedules.AddFileAsync(owner.Id, id, new MemoryStream([1]), "intro.mp4", "video/mp4", Ct));
        await portal.Schedules.AcquireLockAsync(owner.Id, id, Ct);

        var video = await portal.Schedules.AddFileAsync(owner.Id, id, new MemoryStream([1, 2, 3]), "intro.mp4", "video/mp4", Ct);
        var picture = await portal.Schedules.AddFileAsync(owner.Id, id, new MemoryStream([4, 5]), @"C:\Users\x\cross.png", null, Ct);
        Assert.IsType<VideoItem>(video);
        Assert.Equal("cross.png", Assert.IsType<ImageItem>(picture).FileName);
        await Assert.ThrowsAsync<PortalException>(() => portal.Schedules.AddFileAsync(owner.Id, id, new MemoryStream([1]), "virus.exe", null, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Schedules.AddFileAsync(owner.Id, id, new MemoryStream(new byte[2 * 1024 * 1024]), "big.mp4", null, Ct));

        var detail = await portal.Schedules.GetAsync(owner.Id, id, Ct);
        Assert.Equal(2, detail.Files.Count);
        var version = await portal.Schedules.SaveAsync(owner.Id, id, detail.Version, Sunday, "Service", ScheduleStatus.Final, [video, picture], Ct);

        var fileId = OrganisationFiles.FileIdOf(((VideoItem)video).Path)!.Value;
        var opened = await portal.Schedules.OpenFileAsync(owner.Id, id, fileId, Ct);
        await using (var content = opened!.Value.Content)
        {
            var bytes = new MemoryStream();
            await content.CopyToAsync(bytes, Ct);
            Assert.Equal([1, 2, 3], bytes.ToArray());
        }

        Assert.Equal("intro.mp4", opened.Value.FileName);
        Assert.Null(await portal.Schedules.OpenFileAsync(owner.Id, Guid.NewGuid(), fileId, Ct));

        var package = Path.Combine(portal.DataDirectory, "export" + ScheduleFile.Extension);
        await using (var output = File.Create(package))
        {
            Assert.Equal("2026-12-13 Service.cbschedule", await portal.Schedules.WritePackageAsync(owner.Id, id, output, Ct));
        }

        var loaded = await ScheduleFile.LoadAsync(package, Path.Combine(portal.DataDirectory, "unpacked"), Ct);
        Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(((VideoItem)loaded.Items[0]).Path, Ct));
        Assert.Equal("intro.mp4", ((VideoItem)loaded.Items[0]).FileName);

        // The picture is dropped: its file goes.
        await portal.Schedules.SaveAsync(owner.Id, id, version, Sunday, "Service", ScheduleStatus.Final, [video], Ct);
        Assert.Single((await portal.Schedules.GetAsync(owner.Id, id, Ct)).Files);
        var folder = Path.Combine(portal.DataDirectory, "organisations", owner.OrganisationId.ToString("N"), "files");
        Assert.Single(Directory.GetFiles(folder));

        // Deleting moves the schedule to the trash, with its files and notes, out of sight.
        var member = await portal.AddMemberAsync(owner);
        await portal.Notes.SendAsync(member.Id, owner.Id, "Check the video", id, Ct);
        await portal.Notes.SendAsync(owner.Id, owner.Id, "Not about a schedule", null, Ct);
        Assert.Equal(1, await portal.Notes.UnreadCountAsync(owner.Id, Ct));
        await portal.Schedules.DeleteAsync(owner.Id, id, Ct);
        Assert.Empty(await portal.Schedules.ListAsync(owner.Id, null, null, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Schedules.GetAsync(owner.Id, id, Ct));
        Assert.Equal("Not about a schedule", Assert.Single(await portal.Notes.ListAsync(owner.Id, cancellationToken: Ct)).Text);
        Assert.Equal(0, await portal.Notes.UnreadCountAsync(owner.Id, Ct));
        Assert.Single(Directory.GetFiles(folder));
        var deleted = Assert.Single(await portal.Schedules.ListDeletedAsync(owner.Id, Ct));
        Assert.Equal(("Service", deleted.DeletedAt + Cantibeam.Portal.Services.Planning.ScheduleService.TrashLifetime), (deleted.Title, deleted.PurgedAt));
        Assert.Equal(owner.DisplayName, deleted.DeletedBy);

        // Restored as it was; then, deleted again and left in the trash, it goes for good after 14 days.
        await portal.Schedules.RestoreAsync(owner.Id, id, Ct);
        Assert.Equal(ScheduleStatus.Final, (await portal.Schedules.GetAsync(owner.Id, id, Ct)).Status);
        Assert.Equal(2, (await portal.Notes.ListAsync(owner.Id, cancellationToken: Ct)).Count);
        Assert.Empty(await portal.Schedules.ListDeletedAsync(owner.Id, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Schedules.RestoreAsync(owner.Id, id, Ct));
        await portal.Schedules.DeleteAsync(owner.Id, id, Ct);
        portal.Clock.Advance(TimeSpan.FromDays(13));
        Assert.Equal(0, await portal.Schedules.PurgeExpiredAsync(Ct));
        portal.Clock.Advance(TimeSpan.FromDays(2));
        Assert.Equal(1, await portal.Schedules.PurgeExpiredAsync(Ct));
        Assert.Empty(Directory.GetFiles(folder));
        Assert.Empty(await portal.Schedules.ListDeletedAsync(owner.Id, Ct));
        Assert.Equal("Not about a schedule", Assert.Single(await portal.Notes.ListAsync(owner.Id, cancellationToken: Ct)).Text);
    }

    [Fact]
    public async Task Schedules_past_their_retention_are_deleted_per_organisation()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var other = await portal.RegisterAsync("other@example.org", "Other");
        await portal.Organisations.UpdateSettingsAsync(other.Id, new("Other", "en", 60), Ct);
        await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 11, 1), "Old", cancellationToken: Ct);
        await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 11, 22), "Recent", cancellationToken: Ct);
        await portal.Schedules.CreateAsync(other.Id, new DateOnly(2026, 11, 1), "Kept longer", cancellationToken: Ct);

        Assert.Equal(1, await portal.Schedules.PurgeExpiredAsync(Ct));
        Assert.Equal(["Recent"], (await portal.Schedules.ListAsync(owner.Id, null, null, Ct)).Select(s => s.Title));
        Assert.Single(await portal.Schedules.ListAsync(other.Id, null, null, Ct));
    }

    [Fact]
    public async Task Organisations_never_see_each_others_schedules()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var stranger = await portal.RegisterAsync("other@example.org", "Other");
        var id = await portal.Schedules.CreateAsync(owner.Id, Sunday, "Private", cancellationToken: Ct);
        Assert.Empty(await portal.Schedules.ListAsync(stranger.Id, null, null, Ct));
        Assert.Equal(PortalErrorKind.NotFound, (await Assert.ThrowsAsync<PortalException>(() => portal.Schedules.GetAsync(stranger.Id, id, Ct))).Kind);
        Assert.Equal(PortalErrorKind.NotFound, (await Assert.ThrowsAsync<PortalException>(() => portal.Schedules.AcquireLockAsync(stranger.Id, id, Ct))).Kind);
        await Assert.ThrowsAsync<PortalException>(() => portal.Schedules.DeleteAsync(stranger.Id, id, Ct));
        await portal.Schedules.ReleaseLockAsync(stranger.Id, id, Ct);
        await using var db = portal.Portal.For(stranger.OrganisationId);
        Assert.Equal(0, await db.Schedules.CountAsync(Ct));
        await using var none = portal.Portal.Unscoped();
        Assert.Equal(0, await none.Schedules.CountAsync(Ct));
    }

    [Fact]
    public async Task Status_can_be_set_without_editing()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var id = await portal.Schedules.CreateAsync(owner.Id, Sunday, "Service", ScheduleStatus.Final, Ct);
        await portal.Schedules.SetStatusAsync(owner.Id, id, ScheduleStatus.Draft, Ct);
        Assert.Equal(ScheduleStatus.Draft, (await portal.Schedules.GetAsync(owner.Id, id, Ct)).Status);
    }
}
