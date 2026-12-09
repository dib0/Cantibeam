using System.IO.Compression;
using Cantibeam.Core.Songs;
using Cantibeam.Core.Storage;
using Cantibeam.Import.Songs.Formats;

namespace Cantibeam.App.Tests.ViewModels;

public class LibraryExportTests
{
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
