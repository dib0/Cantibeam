using System.IO.Compression;
using System.Text.Json.Nodes;
using Cantibeam.Core.Settings;
using Cantibeam.Core.Songs;
using Cantibeam.Core.Storage;
using Microsoft.Data.Sqlite;

namespace Cantibeam.Tests;

public sealed class BackupRestoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-restore-").FullName;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<AppPaths> DataFolderWith(params string[] titles)
    {
        var paths = new AppPaths(Path.Combine(_dir, "data"));
        paths.EnsureCreated();
        using var repo = new SongRepository(paths.DatabaseFile);
        await repo.InitialiseAsync(Ct);
        foreach (var title in titles)
        {
            await repo.SaveAsync(new Song { Title = title, Lyrics = "Verse 1\nla" }, Ct);
        }

        return paths;
    }

    private static async Task<string[]> Titles(AppPaths paths)
    {
        using var repo = new SongRepository(paths.DatabaseFile);
        await repo.InitialiseAsync(Ct);
        var songs = await repo.GetAllSummariesAsync(Ct);
        SqliteConnection.ClearAllPools();
        return [.. songs.Select(s => s.Title).Order(StringComparer.Ordinal)];
    }

    [Fact]
    public async Task Automatic_backups_keep_only_the_newest_and_leave_other_backups_alone()
    {
        var paths = await DataFolderWith("Amazing Grace");
        var folder = AutomaticBackup.FolderFor(paths, new AppSettings());
        Assert.Equal(paths.BackupsDirectory, folder);
        Assert.Equal(Path.GetFullPath(Path.Combine(_dir, "elsewhere")), AutomaticBackup.FolderFor(paths, new AppSettings { AutoBackupFolder = Path.Combine(_dir, "elsewhere") }));

        // A backup made by hand in the same folder is never deleted.
        Directory.CreateDirectory(folder);
        var manual = Path.Combine(folder, LibraryBackup.SuggestedName(new DateTime(2026, 1, 1)));
        await LibraryBackup.CreateAsync(paths, manual, cancellationToken: Ct);

        // Its time comes from the file, the others' from their names: date it before them, or the test
        // would depend on the time it runs.
        File.SetLastWriteTime(manual, new DateTime(2026, 1, 1, 12, 0, 0));

        var start = new DateTime(2026, 12, 10, 9, 0, 0);
        for (var i = 0; i < 4; i++)
        {
            var made = await AutomaticBackup.RunAsync(paths, folder, keep: 3, start.AddMinutes(i), Ct);
            Assert.EndsWith(AutomaticBackup.FileName(start.AddMinutes(i)), made, StringComparison.Ordinal);
        }

        Assert.Equal("Cantibeam automatic backup 2026-12-10 090000.zip", AutomaticBackup.FileName(start));
        var list = AutomaticBackup.List(folder, folder, Path.Combine(_dir, "missing"));
        Assert.Equal(4, list.Count);
        Assert.Equal([start.AddMinutes(3), start.AddMinutes(2), start.AddMinutes(1)], list.Where(b => b.Kind == BackupKind.Automatic).Select(b => b.Created));
        var hand = Assert.Single(list, b => b.Kind == BackupKind.Manual);
        Assert.Equal(manual, hand.Path);
        Assert.Equal("Made by hand", hand.KindText);
        Assert.Equal("Automatic", list[0].KindText);
        Assert.EndsWith("KB", list[0].SizeText, StringComparison.Ordinal);
        Assert.Contains("Automatic", list[0].ToString(), StringComparison.Ordinal);
        Assert.Equal(list[0].Name, Path.GetFileName(list[0].Path));

        // Keeping fewer deletes more; a zip that is no backup is not listed.
        await File.WriteAllTextAsync(Path.Combine(folder, "notes.zip"), "x", Ct);
        Assert.Equal(2, AutomaticBackup.Prune(folder, 1).Count);
        Assert.Equal(2, AutomaticBackup.List(folder).Count);
        Assert.Empty(AutomaticBackup.Prune(Path.Combine(_dir, "missing"), 1));
    }

    [Fact]
    public void Older_automatic_backups_are_kept_spread_over_days_and_weeks()
    {
        var folder = Path.Combine(_dir, "spread");
        Directory.CreateDirectory(folder);

        // Ten starts on Sunday 13 December, three on Thursday 10th, two a day on 1st-6th, and one in November.
        var made = new List<DateTime>();
        made.AddRange(Enumerable.Range(0, 10).Select(i => new DateTime(2026, 12, 13, 9, i, 0)));
        made.AddRange(Enumerable.Range(0, 3).Select(i => new DateTime(2026, 12, 10, 19, i, 0)));
        made.AddRange(Enumerable.Range(1, 6).SelectMany(d => new[] { new DateTime(2026, 12, d, 8, 0, 0), new DateTime(2026, 12, d, 20, 0, 0) }));
        made.Add(new DateTime(2026, 11, 1, 9, 0, 0));
        foreach (var time in made)
        {
            File.WriteAllText(Path.Combine(folder, AutomaticBackup.FileName(time)), "x");
        }

        AutomaticBackup.Prune(folder, keep: 3);

        var left = Directory.EnumerateFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal).Reverse().ToList();
        DateTime[] expected =
        [
            // The newest three, all from Sunday.
            new(2026, 12, 13, 9, 9, 0), new(2026, 12, 13, 9, 8, 0), new(2026, 12, 13, 9, 7, 0),
            // The newest of each of the last seven days with backups.
            new(2026, 12, 10, 19, 2, 0), new(2026, 12, 6, 20, 0, 0), new(2026, 12, 5, 20, 0, 0), new(2026, 12, 4, 20, 0, 0),
            new(2026, 12, 3, 20, 0, 0), new(2026, 12, 2, 20, 0, 0),
            // The newest of each of the last four weeks with backups (Sunday to Saturday): 13th, 6th-10th, 1st-5th, and November.
            new(2026, 11, 1, 9, 0, 0),
        ];
        Assert.Equal(expected.Select(AutomaticBackup.FileName), left);
    }

    [Fact]
    public async Task Whether_there_is_anything_to_back_up()
    {
        var paths = new AppPaths(Path.Combine(_dir, "fresh"));
        paths.EnsureCreated();
        Assert.False(AutomaticBackup.HasFiles(paths));
        await File.WriteAllTextAsync(Path.Combine(paths.SchedulesDirectory, "sunday.cbschedule"), "x", Ct);
        Assert.True(AutomaticBackup.HasFiles(paths));
    }

    [Fact]
    public async Task A_restore_puts_the_backup_back_and_keeps_this_computers_secrets()
    {
        var paths = await DataFolderWith("Amazing Grace");
        await File.WriteAllTextAsync(paths.SettingsFile, """{ "ChurchCcliNumber": "111", "AiApiKeys": { "Claude": "old-secret" } }""", Ct);
        await File.WriteAllTextAsync(Path.Combine(paths.BiblesDirectory, "kjv.xml"), "<bible/>", Ct);
        var backup = Path.Combine(_dir, "backup.zip");
        await LibraryBackup.CreateAsync(paths, backup, cancellationToken: Ct);

        // After the backup: another song, the Bible gone, other settings and a new key, a write-ahead log left behind.
        using (var repo = new SongRepository(paths.DatabaseFile))
        {
            await repo.InitialiseAsync(Ct);
            await repo.SaveAsync(new Song { Title = "Later Song" }, Ct);
        }

        SqliteConnection.ClearAllPools();
        File.Delete(Path.Combine(paths.BiblesDirectory, "kjv.xml"));
        await File.WriteAllTextAsync(Path.Combine(paths.MediaDirectory, "new.png"), "x", Ct);
        await File.WriteAllTextAsync(paths.SettingsFile, """{ "ChurchCcliNumber": "222", "AiApiKeys": { "Claude": "new-secret" }, "McpToken": "token", "StandbyToken": "standby", "ApiBibleKey": "bible-key" }""", Ct);
        await File.WriteAllTextAsync(paths.DatabaseFile + "-wal", "stale", Ct);

        var now = new DateTime(2026, 12, 10, 10, 0, 0);
        var before = await LibraryRestore.RestoreAsync(paths, backup, now, Ct);

        Assert.Equal(["Amazing Grace"], await Titles(paths));
        Assert.True(File.Exists(Path.Combine(paths.BiblesDirectory, "kjv.xml")));
        Assert.False(File.Exists(Path.Combine(paths.MediaDirectory, "new.png")));
        Assert.False(File.Exists(paths.DatabaseFile + "-wal"));
        var settings = JsonNode.Parse(await File.ReadAllTextAsync(paths.SettingsFile, Ct))!.AsObject();
        Assert.Equal("111", (string?)settings["ChurchCcliNumber"]);
        Assert.Equal("new-secret", (string?)settings["AiApiKeys"]!["Claude"]);
        Assert.Equal("bible-key", (string?)settings["ApiBibleKey"]);
        Assert.Equal("token", (string?)settings["McpToken"]);
        Assert.Equal("standby", (string?)settings["StandbyToken"]);
        Assert.False(Directory.Exists(Path.Combine(paths.Root, "restore-staging")));
        Assert.False(Directory.Exists(Path.Combine(paths.Root, "restore-previous")));

        // What was there before the restore is kept as a backup of its own, and can be restored in turn.
        Assert.Equal(Path.Combine(paths.BackupsDirectory, "Cantibeam backup before restore 2026-12-10 100000.zip"), before);
        var listed = Assert.Single(AutomaticBackup.List(paths.BackupsDirectory));
        Assert.Equal(BackupKind.BeforeRestore, listed.Kind);
        Assert.Equal("Before a restore", listed.KindText);
        await LibraryRestore.RestoreAsync(paths, before!, now.AddMinutes(1), Ct);
        Assert.Equal(["Amazing Grace", "Later Song"], await Titles(paths));
        Assert.True(File.Exists(Path.Combine(paths.MediaDirectory, "new.png")));
    }

    [Fact]
    public async Task A_restore_forgets_what_the_portal_sync_saw_so_nothing_newer_is_deleted()
    {
        var paths = await DataFolderWith("Amazing Grace");
        var backup = Path.Combine(_dir, "backup.zip");
        await LibraryBackup.CreateAsync(paths, backup, cancellationToken: Ct);

        // Synced after the backup: the sync state lists a picture the restored library does not have.
        await File.WriteAllTextAsync(paths.PortalSyncStateFile, """{ "cursor": 42, "files": { "media/new.png": "abc" } }""", Ct);
        Assert.Equal(Path.Combine(paths.Root, "portal-sync.json"), paths.PortalSyncStateFile);

        await LibraryRestore.RestoreAsync(paths, backup, new DateTime(2026, 12, 18, 10, 0, 0), Ct);

        Assert.False(File.Exists(paths.PortalSyncStateFile));
        Assert.False(Directory.Exists(Path.Combine(paths.Root, "restore-previous")));
    }

    [Fact]
    public async Task A_damaged_song_database_is_kept_aside_and_the_newest_backup_that_opens_put_back()
    {
        var paths = await DataFolderWith("Amazing Grace");
        Directory.CreateDirectory(paths.BackupsDirectory);
        var good = await AutomaticBackup.RunAsync(paths, paths.BackupsDirectory, keep: 10, new DateTime(2026, 12, 1, 9, 0, 0), Ct);

        // A newer backup whose song database is itself damaged is passed over.
        var bad = Path.Combine(paths.BackupsDirectory, AutomaticBackup.FileName(new DateTime(2026, 12, 2, 9, 0, 0)));
        File.Copy(good, bad);
        using (var zip = ZipFile.Open(bad, ZipArchiveMode.Update))
        {
            zip.GetEntry("cantibeam.db")!.Delete();
            await using var writer = new StreamWriter(await zip.CreateEntry("cantibeam.db").OpenAsync(Ct));
            await writer.WriteAsync("not a database at all, just text that is long enough to be read");
        }

        SqliteConnection.ClearAllPools();
        await File.WriteAllTextAsync(paths.DatabaseFile, "garbage garbage garbage garbage garbage garbage garbage garbage garbage garbage", Ct);
        var now = new DateTime(2026, 12, 18, 10, 0, 0);

        var result = await DatabaseRepair.RepairAsync(paths, [paths.BackupsDirectory, Path.Combine(_dir, "missing")], "file is not a database", now, Ct);

        Assert.Equal(good, result.RestoredFrom);
        Assert.Equal(paths.DatabaseFile + ".damaged-20261218-100000", result.DamagedCopy);
        Assert.StartsWith("garbage", await File.ReadAllTextAsync(result.DamagedCopy, Ct), StringComparison.Ordinal);
        Assert.Equal(["Amazing Grace"], await Titles(paths));
        Assert.Contains(Path.GetFileName(good), result.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(paths.DatabaseFile + ".repair"));
    }

    [Fact]
    public async Task Without_a_usable_backup_a_damaged_song_database_makes_way_for_an_empty_one()
    {
        var paths = await DataFolderWith("Amazing Grace");
        SqliteConnection.ClearAllPools();
        await File.WriteAllTextAsync(paths.DatabaseFile, "garbage garbage garbage garbage garbage garbage garbage garbage garbage garbage", Ct);
        await File.WriteAllTextAsync(paths.DatabaseFile + "-wal", "stale", Ct);

        var result = await DatabaseRepair.RepairAsync(paths, [paths.BackupsDirectory], "file is not a database", new DateTime(2026, 12, 18, 10, 0, 0), Ct);

        Assert.Null(result.RestoredFrom);
        Assert.False(File.Exists(paths.DatabaseFile));
        Assert.True(File.Exists(result.DamagedCopy + "-wal"));
        Assert.Contains("empty library", result.Message, StringComparison.Ordinal);
        Assert.Empty(await Titles(paths));
    }

    [Fact]
    public async Task A_restore_is_planned_for_the_next_start_and_done_once()
    {
        var paths = await DataFolderWith("Amazing Grace");
        var backup = Path.Combine(_dir, "backup.zip");
        await LibraryBackup.CreateAsync(paths, backup, cancellationToken: Ct);
        using (var repo = new SongRepository(paths.DatabaseFile))
        {
            await repo.InitialiseAsync(Ct);
            await repo.SaveAsync(new Song { Title = "Later Song" }, Ct);
        }

        SqliteConnection.ClearAllPools();
        Assert.Null(await LibraryRestore.ApplyPendingAsync(paths, DateTime.Now, Ct));

        LibraryRestore.Plan(paths, backup);
        Assert.True(LibraryRestore.IsPending(paths));
        LibraryRestore.Cancel(paths);
        Assert.False(LibraryRestore.IsPending(paths));

        LibraryRestore.Plan(paths, backup);
        var result = await LibraryRestore.ApplyPendingAsync(paths, new DateTime(2026, 12, 10, 11, 0, 0), Ct);
        Assert.NotNull(result);
        Assert.True(result.Succeeded);
        Assert.Equal("backup.zip was restored. What was there before is kept in Cantibeam backup before restore 2026-12-10 110000.zip.", result.Message.Replace(paths.BackupsDirectory + Path.DirectorySeparatorChar, string.Empty, StringComparison.Ordinal));
        Assert.False(LibraryRestore.IsPending(paths));
        Assert.Equal(["Amazing Grace"], await Titles(paths));
        Assert.Null(await LibraryRestore.ApplyPendingAsync(paths, DateTime.Now, Ct));
    }

    [Fact]
    public async Task A_missing_or_wrong_backup_changes_nothing()
    {
        var paths = await DataFolderWith("Amazing Grace");
        var notBackup = Path.Combine(_dir, "photos.zip");
        using (ZipFile.Open(notBackup, ZipArchiveMode.Create))
        {
        }

        Assert.Throws<InvalidDataException>(() => LibraryRestore.Plan(paths, notBackup));
        await Assert.ThrowsAsync<InvalidDataException>(() => LibraryRestore.RestoreAsync(paths, notBackup, DateTime.Now, Ct));

        // Planned, then the file went away.
        var backup = Path.Combine(_dir, "backup.zip");
        await LibraryBackup.CreateAsync(paths, backup, cancellationToken: Ct);
        LibraryRestore.Plan(paths, backup);
        File.Delete(backup);
        var missing = await LibraryRestore.ApplyPendingAsync(paths, DateTime.Now, Ct);
        Assert.False(missing!.Succeeded);
        Assert.Equal("The backup to restore was not found. Nothing was changed.", missing.Message);
        Assert.False(LibraryRestore.IsPending(paths));

        // A damaged plan file is dropped too.
        await File.WriteAllTextAsync(Path.Combine(paths.Root, "restore-pending.json"), "{ broken", Ct);
        Assert.False((await LibraryRestore.ApplyPendingAsync(paths, DateTime.Now, Ct))!.Succeeded);

        // A backup with an unsafe name in it stops before anything is swapped.
        var evil = Path.Combine(_dir, "evil.zip");
        using (var zip = ZipFile.Open(evil, ZipArchiveMode.Create))
        {
            zip.CreateEntry(LibraryBackup.ManifestName);
            zip.CreateEntry("media/../../../escape.txt");
        }

        LibraryRestore.Plan(paths, evil);
        var refused = await LibraryRestore.ApplyPendingAsync(paths, DateTime.Now, Ct);
        Assert.False(refused!.Succeeded);
        Assert.StartsWith("The backup could not be restored, nothing was changed:", refused.Message, StringComparison.Ordinal);
        Assert.Equal(["Amazing Grace"], await Titles(paths));
        Assert.False(File.Exists(Path.Combine(_dir, "escape.txt")));
    }
}
