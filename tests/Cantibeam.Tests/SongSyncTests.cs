using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;
using Cantibeam.Core.Storage;
using Microsoft.Data.Sqlite;

namespace Cantibeam.Tests;

/// <summary>The local side of the portal sync in the song database (schema version 3).</summary>
public sealed class SongSyncTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-sync-").FullName;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private async Task<SongRepository> OpenAsync(string name = "db.sqlite")
    {
        var repo = new SongRepository(Path.Combine(_dir, name));
        await repo.InitialiseAsync(TestContext.Current.CancellationToken);
        return repo;
    }

    [Fact]
    public async Task New_and_changed_songs_are_pending_until_marked_synced()
    {
        var ct = TestContext.Current.CancellationToken;
        using var repo = await OpenAsync();
        var song = new Song { Title = "Be Thou My Vision", Lyrics = "Be thou my vision" };
        await repo.SaveAsync(song, ct);
        Assert.NotEqual(Guid.Empty, song.SyncId);

        var (changed, deleted) = await repo.GetPendingSongChangesAsync(ct);
        Assert.Equal(song.SyncId, Assert.Single(changed).SyncId);
        Assert.Empty(deleted);

        await repo.MarkSongsSyncedAsync(changed, [], ct);
        Assert.Empty((await repo.GetPendingSongChangesAsync(ct)).Changed);

        // Saving keeps the id and makes the song pending again.
        var id = song.SyncId;
        song.Author = "Irish traditional";
        await repo.SaveAsync(song, ct);
        Assert.Equal(id, song.SyncId);
        Assert.Equal(id, Assert.Single((await repo.GetPendingSongChangesAsync(ct)).Changed).SyncId);
        Assert.Equal(id, (await repo.GetAsync(song.Id, ct))!.SyncId);
    }

    [Fact]
    public async Task A_song_changed_while_it_was_being_sent_stays_pending()
    {
        var ct = TestContext.Current.CancellationToken;
        using var repo = await OpenAsync();
        var song = new Song { Title = "Abide With Me" };
        await repo.SaveAsync(song, ct);
        var (sent, _) = await repo.GetPendingSongChangesAsync(ct);
        await Task.Delay(5, ct);
        song.Lyrics = "Abide with me, fast falls the eventide";
        await repo.SaveAsync(song, ct);

        await repo.MarkSongsSyncedAsync(sent, [], ct);
        Assert.Single((await repo.GetPendingSongChangesAsync(ct)).Changed);
    }

    [Fact]
    public async Task A_copy_of_a_library_song_saved_as_new_gets_its_own_id()
    {
        var ct = TestContext.Current.CancellationToken;
        using var repo = await OpenAsync();
        var song = new Song { Title = "Original" };
        await repo.SaveAsync(song, ct);
        var copy = song.Clone();
        copy.Id = 0;
        copy.Title = "Copy";
        await repo.SaveAsync(copy, ct);
        Assert.NotEqual(song.SyncId, copy.SyncId);
    }

    [Fact]
    public async Task An_import_that_updates_a_song_keeps_its_sync_id()
    {
        var ct = TestContext.Current.CancellationToken;
        using var repo = await OpenAsync();
        await repo.ImportAsync([(new Song { Title = "Imported" }, "quelea", "1")], cancellationToken: ct);
        var first = (await repo.GetPendingSongChangesAsync(ct)).Changed.Single().SyncId;
        var again = new Song { Title = "Imported again" };
        await repo.ImportAsync([(again, "quelea", "1")], cancellationToken: ct);
        Assert.Equal(first, again.SyncId);
        Assert.Equal(first, (await repo.GetPendingSongChangesAsync(ct)).Changed.Single().SyncId);
    }

    [Fact]
    public async Task Deleting_a_song_leaves_a_tombstone_until_it_is_sent()
    {
        var ct = TestContext.Current.CancellationToken;
        using var repo = await OpenAsync();
        var song = new Song { Title = "Gone" };
        await repo.SaveAsync(song, ct);
        await repo.DeleteAsync(song.Id, ct);

        var (changed, deleted) = await repo.GetPendingSongChangesAsync(ct);
        Assert.Empty(changed);
        var tombstone = Assert.Single(deleted);
        Assert.Equal(song.SyncId, tombstone.SyncId);

        await repo.MarkSongsSyncedAsync([], [tombstone.SyncId], ct);
        Assert.Empty((await repo.GetPendingSongChangesAsync(ct)).Deleted);
    }

    [Fact]
    public async Task Remote_changes_are_applied_unless_the_local_change_is_newer()
    {
        var ct = TestContext.Current.CancellationToken;
        using var repo = await OpenAsync();
        var local = new Song { Title = "Local" };
        await repo.SaveAsync(local, ct);

        var newRemote = new Song { SyncId = Guid.NewGuid(), Title = "From the portal", Modified = DateTimeOffset.UtcNow.AddMinutes(-5) };
        var olderEdit = local.Clone();
        olderEdit.Title = "Older edit elsewhere";
        olderEdit.Modified = local.Modified.AddMinutes(-1);
        Assert.Equal(1, await repo.ApplyRemoteSongChangesAsync([newRemote, olderEdit, new Song { Title = "No id" }], [], cancellationToken: ct));

        var all = await repo.GetAllSummariesAsync(ct);
        Assert.Equal(["From the portal", "Local"], all.Select(s => s.Title));

        // A song from the portal is not sent back, and keeps the portal's time.
        var pending = (await repo.GetPendingSongChangesAsync(ct)).Changed;
        Assert.Equal("Local", Assert.Single(pending).Title);
        var stored = await repo.GetAsync(all[0].Id, ct);
        Assert.Equal(newRemote.Modified, stored!.Modified);
        Assert.Equal(newRemote.SyncId, stored.SyncId);

        // A newer remote edit wins over the local one.
        var newerEdit = local.Clone();
        newerEdit.Title = "Newer edit elsewhere";
        newerEdit.Modified = DateTimeOffset.UtcNow.AddMinutes(1);
        Assert.Equal(1, await repo.ApplyRemoteSongChangesAsync([newerEdit], [], cancellationToken: ct));
        Assert.Equal("Newer edit elsewhere", (await repo.GetAsync(local.Id, ct))!.Title);
        Assert.Empty((await repo.GetPendingSongChangesAsync(ct)).Changed);
    }

    [Fact]
    public async Task Remote_deletions_remove_songs_unless_changed_here_later()
    {
        var ct = TestContext.Current.CancellationToken;
        using var repo = await OpenAsync();
        var synced = new Song { Title = "Synced" };
        var edited = new Song { Title = "Edited here" };
        await repo.SaveAsync(synced, ct);
        await repo.SaveAsync(edited, ct);
        await repo.MarkSongsSyncedAsync([synced], [], ct);

        var count = await repo.ApplyRemoteSongChangesAsync([],
        [
            new SongTombstone(synced.SyncId, DateTimeOffset.UtcNow.AddHours(-1)),
            new SongTombstone(edited.SyncId, DateTimeOffset.UtcNow.AddHours(-1)),
            new SongTombstone(Guid.NewGuid(), DateTimeOffset.UtcNow),
        ], cancellationToken: ct);
        Assert.Equal(1, count);
        Assert.Equal("Edited here", Assert.Single(await repo.GetAllSummariesAsync(ct)).Title);
        // A deletion from the portal is not sent back to it.
        Assert.Empty((await repo.GetPendingSongChangesAsync(ct)).Deleted);
        Assert.Equal(0, await repo.ApplyRemoteSongChangesAsync([], [], cancellationToken: ct));
    }

    [Fact]
    public async Task Uses_are_sent_once_and_uses_from_elsewhere_are_added_once()
    {
        var ct = TestContext.Current.CancellationToken;
        using var repo = await OpenAsync();
        var song = new Song { Title = "Used", Ccli = "123" };
        await repo.SaveAsync(song, ct);
        var sunday = new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);
        await repo.RecordUseAsync(song, sunday, ct);

        var pending = await repo.GetPendingUsesAsync(ct);
        var use = Assert.Single(pending);
        Assert.Equal(song.SyncId, use.SongSyncId);
        Assert.Equal(sunday, use.Use.UsedAt);
        await repo.MarkUsesSyncedAsync([use.SyncId], ct);
        Assert.Empty(await repo.GetPendingUsesAsync(ct));

        var remote = new SyncedSongUse(Guid.NewGuid(), song.SyncId, new SongUse(null, "Used", string.Empty, "123", string.Empty, sunday.AddDays(7)));
        var visitor = new SyncedSongUse(Guid.NewGuid(), null, new SongUse(null, "Visitor", string.Empty, string.Empty, string.Empty, sunday.AddDays(7)));
        Assert.Equal(2, await repo.ImportRemoteUsesAsync([remote, visitor, use], ct));
        Assert.Equal(0, await repo.ImportRemoteUsesAsync([remote], ct));

        var uses = await repo.GetUsesAsync(sunday.AddDays(-1), sunday.AddDays(30), ct);
        Assert.Equal(3, uses.Count);
        Assert.Equal(song.Id, uses.Single(u => u.UsedAt == sunday.AddDays(7) && u.Title == "Used").SongId);
        Assert.Empty(await repo.GetPendingUsesAsync(ct));
    }

    [Fact]
    public async Task A_version_2_database_gets_sync_ids_for_its_songs_and_uses()
    {
        var ct = TestContext.Current.CancellationToken;
        var file = Path.Combine(_dir, "v2.sqlite");
        using (var connection = new SqliteConnection($"Data Source={file}"))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE songs (id INTEGER PRIMARY KEY AUTOINCREMENT, title TEXT NOT NULL, author TEXT NOT NULL DEFAULT '', lyrics TEXT NOT NULL DEFAULT '',
                    ccli TEXT NOT NULL DEFAULT '', copyright TEXT NOT NULL DEFAULT '', year TEXT NOT NULL DEFAULT '', publisher TEXT NOT NULL DEFAULT '',
                    song_key TEXT NOT NULL DEFAULT '', capo TEXT NOT NULL DEFAULT '', notes TEXT NOT NULL DEFAULT '', sequence TEXT NOT NULL DEFAULT '',
                    theme_name TEXT NULL, translations TEXT NOT NULL DEFAULT '{}', modified TEXT NOT NULL, source TEXT NULL, source_id TEXT NULL);
                CREATE TABLE song_usage (id INTEGER PRIMARY KEY AUTOINCREMENT, song_id INTEGER NULL, title TEXT NOT NULL, author TEXT NOT NULL DEFAULT '',
                    ccli TEXT NOT NULL DEFAULT '', copyright TEXT NOT NULL DEFAULT '', used_at TEXT NOT NULL);
                CREATE TABLE themes (name TEXT PRIMARY KEY COLLATE NOCASE, data TEXT NOT NULL);
                INSERT INTO songs(title, modified) VALUES ('Old song', '2026-01-01T00:00:00.0000000+00:00');
                INSERT INTO song_usage(song_id, title, used_at) VALUES (1, 'Old song', '2026-01-04T10:00:00.000Z');
                PRAGMA user_version = 2;
                """;
            cmd.ExecuteNonQuery();
        }

        SqliteConnection.ClearAllPools();
        using var repo = new SongRepository(file);
        await repo.InitialiseAsync(ct);
        var song = Assert.Single((await repo.GetPendingSongChangesAsync(ct)).Changed);
        Assert.NotEqual(Guid.Empty, song.SyncId);
        Assert.Equal(song.SyncId, Assert.Single(await repo.GetPendingUsesAsync(ct)).SongSyncId);
    }

    [Fact]
    public async Task Schedule_items_round_trip_through_json_and_a_package_stream()
    {
        var ct = TestContext.Current.CancellationToken;
        var items = new ScheduleItem[]
        {
            new SongItem(new Song { Title = "Song", Lyrics = "Line" }),
            new VideoItem("portal-file:1") { FileName = "intro.mp4" },
            new ImageItem("portal-file:missing") { FileName = "gone.png" },
        };

        var json = ScheduleFile.ItemsToJson(items, p => p);
        var back = ScheduleFile.ItemsFromJson(json, p => p);
        Assert.Equal(["Song", "intro.mp4", "gone.png"], back.Select(i => i.Title));
        Assert.Equal("portal-file:1", ((VideoItem)back[1]).Path);

        var schedule = new Schedule();
        foreach (var item in back)
        {
            schedule.Items.Add(item);
        }

        var package = Path.Combine(_dir, "package" + ScheduleFile.Extension);
        await using (var output = File.Create(package))
        {
            await ScheduleFile.WritePackageAsync(schedule, output,
                (path, _) => Task.FromResult<Stream?>(path == "portal-file:1" ? new MemoryStream([1, 2, 3]) : null), ct);
        }

        var loaded = await ScheduleFile.LoadAsync(package, Path.Combine(_dir, "media"), ct);
        var video = Assert.IsType<VideoItem>(loaded.Items[1]);
        Assert.Equal("intro.mp4", video.FileName);
        Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(video.Path, ct));
        Assert.Equal("portal-file:missing", ((ImageItem)loaded.Items[2]).Path);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("{\"version\":99,\"items\":[]}")]
    public void Items_from_bad_json_are_refused(string json) =>
        Assert.Throws<InvalidDataException>(() => ScheduleFile.ItemsFromJson(json, p => p));

    [Fact]
    public void Item_json_skips_null_and_unknown_items() =>
        Assert.Single(ScheduleFile.ItemsFromJson("{\"version\":1,\"items\":[null,{\"type\":\"hologram\"},{\"type\":\"text\",\"title\":\"T\",\"text\":\"x\"}]}", p => p));
}
