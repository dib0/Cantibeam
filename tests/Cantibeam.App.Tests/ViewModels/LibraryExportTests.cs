using Cantibeam.App.Services;
using System.IO.Compression;
using Cantibeam.Core.Songs;
using Cantibeam.Core.Storage;
using Cantibeam.Import.Songs.Formats;

namespace Cantibeam.App.Tests.ViewModels;

public class LibraryExportTests
{
    [Fact]
    public Task A_backup_is_made_at_startup_and_only_the_newest_are_kept() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var folder = h.Data.Paths.BackupsDirectory;

        // Nothing in the library yet: nothing to back up.
        h.Settings.AutoBackup = true;
        Assert.Equal(TimeSpan.FromSeconds(5), h.Vm.StartupBackupDelay);
        h.Vm.StartupBackupDelay = TimeSpan.Zero;
        await h.Vm.InitialiseAsync();
        await h.Vm.StartupBackup;
        Assert.False(Directory.Exists(folder) && Directory.EnumerateFiles(folder).Any());

        await h.Data.AddSongAsync("Amazing Grace");
        h.Settings.AutoBackupKeep = 2;
        for (var i = 0; i < 3; i++)
        {
            await h.Vm.InitialiseAsync();
            await h.Vm.StartupBackup;
            await Task.Delay(1100); // Backups are named to the second.
        }

        Assert.Equal(2, AutomaticBackup.List(folder).Count(b => b.Kind == BackupKind.Automatic));

        // Turned off: none is made.
        h.Settings.AutoBackup = false;
        await h.Vm.InitialiseAsync();
        await h.Vm.StartupBackup;
        Assert.Equal(2, Directory.EnumerateFiles(folder).Count());

        // A folder that cannot be used is reported, and the start goes on.
        h.Settings.AutoBackup = true;
        h.Settings.AutoBackupFolder = Path.Combine(h.Data.Paths.MediaDirectory, "inside");
        await h.Vm.InitialiseAsync();
        await h.Vm.StartupBackup;
        Assert.Contains(h.Vm.Problems.Entries, p => p.Message.StartsWith("The automatic backup could not be made", StringComparison.Ordinal));
    });

    [Fact]
    public Task Restoring_lists_the_backups_asks_and_starts_again() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        var paths = h.Data.Paths;
        await h.Data.AddSongAsync("Amazing Grace");
        var made = await AutomaticBackup.RunAsync(paths, paths.BackupsDirectory, 10, new DateTime(2026, 12, 10, 9, 0, 0), TestContext.Current.CancellationToken);

        // Cancelled in the list: nothing planned.
        await vm.RestoreBackupCommand.ExecuteAsync(null);
        Assert.Equal(made, Assert.Single(h.Dialogs.BackupsShown!).Path);
        Assert.False(LibraryRestore.IsPending(paths));

        // Chosen but not confirmed.
        h.Dialogs.RestoreChoice = list => list[0].Path;
        h.Dialogs.ConfirmResults.Enqueue(false);
        await vm.RestoreBackupCommand.ExecuteAsync(null);
        Assert.False(LibraryRestore.IsPending(paths));
        Assert.Equal(0, h.Dialogs.Restarts);

        // Confirmed, but the user kept the program open (an unsaved schedule): the plan is dropped.
        h.Dialogs.ConfirmResults.Enqueue(true);
        h.Dialogs.RestartResult = false;
        await vm.RestoreBackupCommand.ExecuteAsync(null);
        Assert.Equal(1, h.Dialogs.Restarts);
        Assert.False(LibraryRestore.IsPending(paths));

        // Confirmed and restarting: the restore waits for the next start.
        h.Dialogs.ConfirmResults.Enqueue(true);
        h.Dialogs.RestartResult = true;
        await vm.RestoreBackupCommand.ExecuteAsync(null);
        Assert.True(LibraryRestore.IsPending(paths));
        LibraryRestore.Cancel(paths);

        // A file that is no backup is said, not planned.
        var other = h.Data.File("photos.zip");
        using (ZipFile.Open(other, ZipArchiveMode.Create))
        {
        }

        h.Dialogs.RestoreChoice = _ => other;
        h.Dialogs.ConfirmResults.Enqueue(true);
        await vm.RestoreBackupCommand.ExecuteAsync(null);
        Assert.Contains(h.Dialogs.Messages, m => m.Message == "photos.zip is not a Cantibeam backup.");
        Assert.False(LibraryRestore.IsPending(paths));
    });

    [Fact]
    public Task A_restore_planned_before_the_start_is_done_and_reported() => UI.Run(async () =>
    {
        var root = Directory.CreateTempSubdirectory("cantibeam-app-").FullName;
        var paths = new AppPaths(root);
        try
        {
            var ct = TestContext.Current.CancellationToken;
            using (var first = await AppServices.StartAsync(paths, ct))
            {
                await first.Songs.SaveAsync(new Song { Title = "Kept" }, ct);
            }

            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            var zip = Path.Combine(Directory.CreateTempSubdirectory("cantibeam-backup-").FullName, "backup.zip");
            await LibraryBackup.CreateAsync(paths, zip, cancellationToken: ct);
            using (var second = await AppServices.StartAsync(paths, ct))
            {
                await second.Songs.SaveAsync(new Song { Title = "Gone after restore" }, ct);
                Assert.Null(second.Restored);
            }

            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            LibraryRestore.Plan(paths, zip);
            using var services = await AppServices.StartAsync(paths, ct);
            Assert.True(services.Restored!.Succeeded);
            Assert.Equal(1, await services.Songs.CountAsync(ct));
            Assert.True(Directory.Exists(paths.ImagesDirectory));
            Assert.True(Directory.Exists(paths.SchedulesDirectory));

            var dialogs = new FakeDialogs();
            using var composition = AppComposition.Create(services, dialogs);
            services.Settings.QueleaImportOffered = true;
            await composition.ViewModel.InitialiseAsync();
            Assert.Contains(dialogs.Messages, m => m.Title == "Restore backup" && m.Message.StartsWith("backup.zip was restored.", StringComparison.Ordinal));
            services.Recovery.Close();
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    });

    [Fact]
    public Task Backing_up_asks_for_a_file_and_says_where_it_went() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        await vm.BackUpLibraryCommand.ExecuteAsync(null); // cancelled: nothing happens
        Assert.DoesNotContain("Backed up", vm.StatusText, StringComparison.Ordinal);

        var zip = Path.Combine(Directory.CreateTempSubdirectory("cantibeam-backup-").FullName, "backup.zip");
        h.Dialogs.SaveFileResults.Enqueue(zip);
        await vm.BackUpLibraryCommand.ExecuteAsync(null);
        Assert.StartsWith("Backed up ", vm.StatusText, StringComparison.Ordinal);
        Assert.True(LibraryBackup.IsBackup(zip));
        using (var archive = ZipFile.OpenRead(zip))
        {
            Assert.NotNull(archive.GetEntry("cantibeam.db"));
        }

        // Stopped.
        h.Dialogs.SaveFileResults.Enqueue(zip);
        h.Dialogs.StopProgress = true;
        await vm.BackUpLibraryCommand.ExecuteAsync(null);
        Assert.Equal("The backup was stopped.", vm.StatusText);
        h.Dialogs.StopProgress = false;

        // Inside the data folder: said, not thrown.
        h.Dialogs.SaveFileResults.Enqueue(Path.Combine(h.Data.Services.Paths.Root, "inside.zip"));
        await vm.BackUpLibraryCommand.ExecuteAsync(null);
        Assert.Contains(h.Dialogs.Messages, m => m.Message.StartsWith("The backup could not be made", StringComparison.Ordinal));
    });

    [Fact]
    public Task Songs_export_to_a_folder_one_file_each_and_read_back() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        var ct = TestContext.Current.CancellationToken;
        var songs = h.Data.Services.Songs;
        await songs.SaveAsync(new Song { Title = "Same", Author = "A", Lyrics = "Verse 1\nG\nFirst one" }, ct);
        await songs.SaveAsync(new Song { Title = "Same", Author = "A", Lyrics = "Verse 1\nSecond one" }, ct);
        var count = await songs.CountAsync(ct);

        await vm.ExportSongsCommand.ExecuteAsync(SongExportFormat.ChordPro); // cancelled
        var folder = Directory.CreateTempSubdirectory("cantibeam-songs-").FullName;
        h.Dialogs.PickFolderResults.Enqueue(Path.Combine(folder, "chordpro"));
        await vm.ExportSongsCommand.ExecuteAsync(SongExportFormat.ChordPro);
        Assert.Equal($"Exported {count} songs to {Path.Combine(folder, "chordpro")}.", vm.StatusText);
        var cho = Directory.GetFiles(Path.Combine(folder, "chordpro"), "*.cho");
        Assert.Equal(count, cho.Length);
        Assert.Contains(cho, f => Path.GetFileName(f) == "Same (A) (2).cho");
        var lyrics = cho.SelectMany(f => ChordProFormat.Parse(File.ReadAllText(f))).Select(s => s.Lyrics).ToArray();
        Assert.Contains(lyrics, l => l.Contains("First one", StringComparison.Ordinal) && l.Contains('G', StringComparison.Ordinal));

        h.Dialogs.PickFolderResults.Enqueue(Path.Combine(folder, "xml"));
        await vm.ExportSongsCommand.ExecuteAsync(SongExportFormat.OpenLyrics);
        var xml = Directory.GetFiles(Path.Combine(folder, "xml"), "*.xml");
        Assert.Equal(count, xml.Length);
        Assert.All(xml, f => OpenLyricsFormat.Parse(System.Xml.Linq.XDocument.Load(f)));

        // A folder that cannot be made is said, not thrown.
        var file = Path.Combine(folder, "a-file");
        await File.WriteAllTextAsync(file, "x", ct);
        h.Dialogs.PickFolderResults.Enqueue(file);
        await vm.ExportSongsCommand.ExecuteAsync(SongExportFormat.OpenLyrics);
        Assert.Contains(h.Dialogs.Messages, m => m.Message.StartsWith("The songs could not be exported", StringComparison.Ordinal));

        h.Dialogs.StopProgress = true;
        h.Dialogs.PickFolderResults.Enqueue(Path.Combine(folder, "stopped"));
        await vm.ExportSongsCommand.ExecuteAsync(SongExportFormat.ChordPro);
        Assert.Equal("The export was stopped.", vm.StatusText);
    });
}
