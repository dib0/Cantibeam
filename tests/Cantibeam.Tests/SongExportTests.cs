using System.IO.Compression;
using System.Text.Json.Nodes;
using Cantibeam.Core.Lyrics;
using Cantibeam.Core.Songs;
using Cantibeam.Core.Storage;
using Cantibeam.Import.Songs.Formats;
using Microsoft.Data.Sqlite;

namespace Cantibeam.Tests;

public sealed class SongExportTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-export-").FullName;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private static Song Grace() => new()
    {
        Title = "Amazing Grace",
        Author = "John Newton, Edwin Excell",
        Copyright = "Public domain",
        Ccli = "22025",
        Key = "G",
        Capo = "2",
        Year = "1779",
        Publisher = "Olney Hymns",
        Notes = "Slowly\nTwice through",
        Sequence = "V1 C V2 C",
        Lyrics = "Verse 1\nG       C\nAmazing grace how sweet\nthe sound\n\nChorus\nD\nMy chains are gone\n\nVerse 2\n'Twas grace that taught",
        Translations = { ["nl"] = "Vers 1\nO genade\n\nRefrein\nMijn ketens\n\nVers 2\nHet was genade" },
    };

    [Fact]
    public void Chords_merge_back_inline()
    {
        Assert.Equal("[G]Amazing [C]grace", InlineChords.Merge("G       C", "Amazing grace"));
        Assert.Equal("Ama[G]zing", InlineChords.Merge("   G", "Amazing"));
        Assert.Equal("[G]Lo[C]rd", InlineChords.Merge("G C", "Lord")); // C stands at column 2
        Assert.Equal("Lord [G] [Em]", InlineChords.Merge("      G  Em", "Lord"));
        Assert.Equal("Lord", InlineChords.Merge("   ", "Lord"));
        Assert.Equal("[D]", InlineChords.Merge("D", string.Empty));
        foreach (var line in new[] { "[G]Amazing [C]grace", "Ama[G]zing", "A[D]men" })
        {
            var (chords, lyric) = InlineChords.Split(line);
            Assert.Equal(line, InlineChords.Merge(chords, lyric));
        }

        Assert.Throws<ArgumentNullException>(() => InlineChords.Merge(null!, "x"));
        Assert.Throws<ArgumentNullException>(() => InlineChords.Merge("x", null!));
    }

    [Fact]
    public void OpenLyrics_export_reads_back_the_same_song()
    {
        var song = Grace();
        var xml = SongExport.ToOpenLyrics(song, new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
        Assert.Equal("0.9", (string?)xml.Root!.Attribute("version"));
        Assert.Equal("2026-12-01T09:00:00", (string?)xml.Root!.Attribute("modifiedDate"));

        var back = OpenLyricsFormat.Parse(System.Xml.Linq.XDocument.Parse(xml.ToString()));
        Assert.Equal(song.Title, back.Title);
        Assert.Equal(song.Author, back.Author);
        Assert.Equal(song.Copyright, back.Copyright);
        Assert.Equal(song.Ccli, back.Ccli);
        Assert.Equal(song.Key, back.Key);
        Assert.Equal(song.Year, back.Year);
        Assert.Equal(song.Publisher, back.Publisher);
        Assert.Equal(song.Notes, back.Notes);
        Assert.Equal(song.Sequence, back.Sequence);
        Assert.Equal(Sections(song.Lyrics), Sections(back.Lyrics));
        Assert.Equal(Sections(song.Translations["nl"]).Select(s => s.Lines), Sections(back.Translations["nl"]).Select(s => s.Lines));
    }

    [Fact]
    public void ChordPro_export_reads_back_the_same_song()
    {
        var song = Grace();
        var text = SongExport.ToChordPro(song);
        Assert.Contains("{start_of_chorus: Chorus}\n[D]My chains are gone\n{end_of_chorus}", text, StringComparison.Ordinal);
        Assert.Contains("[G]Amazing [C]grace how sweet", text, StringComparison.Ordinal);

        var back = Assert.Single(ChordProFormat.Parse(text));
        Assert.Equal(song.Title, back.Title);
        Assert.Equal(song.Author, back.Author);
        Assert.Equal(song.Ccli, back.Ccli);
        Assert.Equal(song.Capo, back.Capo);
        Assert.Equal(song.Year, back.Year);
        Assert.Equal(Sections(song.Lyrics), Sections(back.Lyrics));
    }

    [Fact]
    public void Odd_section_titles_and_untitled_songs_export_too()
    {
        var song = new Song { Title = "Odd", Lyrics = "Pre-Chorus\nGet ready\n\nOutro part\nThe end\n\nChorus 2\nAgain", Sequence = "P OP C2 X" };
        var xml = SongExport.ToOpenLyrics(song).ToString();
        Assert.Contains("name=\"p\"", xml, StringComparison.Ordinal);
        Assert.Contains("name=\"Outro part\"", xml, StringComparison.Ordinal);
        Assert.Contains("name=\"c2\"", xml, StringComparison.Ordinal);
        Assert.Contains("<verseOrder>p c2</verseOrder>", xml, StringComparison.Ordinal); // names with spaces cannot be in the order
        Assert.Contains("name=\"v1\"", SongExport.ToOpenLyrics(new Song { Title = "Plain", Lyrics = "Just one line" }).ToString(), StringComparison.Ordinal);
        Assert.Contains("{start_of_verse}", SongExport.ToChordPro(new Song { Title = "Plain", Lyrics = "Just one line" }), StringComparison.Ordinal);
        Assert.Throws<ArgumentNullException>(() => SongExport.ToOpenLyrics(null!));
        Assert.Throws<ArgumentNullException>(() => SongExport.ToChordPro(null!));
    }

    [Fact]
    public void File_names_are_safe()
    {
        Assert.Equal("Amazing Grace (John Newton).xml", SongExport.FileName(new Song { Title = "Amazing Grace", Author = "John Newton" }, ".xml"));
        Assert.Equal("Why_ Lord_ (A_B).cho", SongExport.FileName(new Song { Title = "Why? Lord:", Author = "A/B" }, ".cho"));
        Assert.Equal("song.cho", SongExport.FileName(new Song { Title = " ... " }, ".cho"));
        Assert.Equal(104, SongExport.FileName(new Song { Title = new string('x', 300) }, ".xml").Length);
        Assert.Throws<ArgumentNullException>(() => SongExport.FileName(null!, ".xml"));
    }

    [Fact]
    public async Task A_backup_waits_for_a_database_that_is_locked_for_a_moment()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(Path.Combine(_dir, "locked"));
        paths.EnsureCreated();
        using var holder = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = paths.DatabaseFile, Pooling = false }.ToString());
        await holder.OpenAsync(ct);
        using var cmd = holder.CreateCommand();
        cmd.CommandText = "CREATE TABLE t (x); BEGIN EXCLUSIVE;";
        await cmd.ExecuteNonQueryAsync(ct);

        var zipFile = Path.Combine(_dir, "locked.zip");
        var copying = new TaskCompletionSource();
        var backup = LibraryBackup.CreateAsync(paths, zipFile, new SyncProgress(_ => copying.TrySetResult()), ct);
        await copying.Task.WaitAsync(ct);
        await Task.Delay(300, ct);
        cmd.CommandText = "COMMIT;";
        await cmd.ExecuteNonQueryAsync(ct);

        Assert.Equal(1, await backup);
        Assert.True(LibraryBackup.IsBackup(zipFile));
    }

    [Fact]
    public async Task A_backup_holds_the_library_without_secrets_or_rebuildable_files()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(Path.Combine(_dir, "data"));
        paths.EnsureCreated();
        using var repo = new SongRepository(paths.DatabaseFile);
        await repo.InitialiseAsync(ct);
        await repo.SaveAsync(Grace(), ct);
        await File.WriteAllTextAsync(paths.SettingsFile, """{ "Language": "nl", "AiApiKeys": { "OpenAi": "secret" }, "mcpToken": "secret", "ChurchCcliNumber": "123" }""", ct);
        await File.WriteAllTextAsync(Path.Combine(paths.BiblesDirectory, "kjv.xml"), "<bible/>", ct);
        await File.WriteAllBytesAsync(Path.Combine(paths.ImagesDirectory, "sky.jpg"), [1, 2, 3], ct);
        Directory.CreateDirectory(paths.CacheDirectory);
        await File.WriteAllTextAsync(Path.Combine(paths.CacheDirectory, "page.png"), "x", ct);
        await File.WriteAllTextAsync(Path.Combine(paths.LogsDirectory, "log.txt"), "x", ct);
        await File.WriteAllTextAsync(paths.RemoteCertificateFile, "x", ct);

        var zipFile = Path.Combine(_dir, LibraryBackup.SuggestedName(new DateTime(2026, 12, 9)));
        Assert.EndsWith("Cantibeam backup 2026-12-09.zip", zipFile, StringComparison.Ordinal);
        var steps = new List<string>();
        var files = await LibraryBackup.CreateAsync(paths, zipFile, new SyncProgress(steps.Add), ct);
        Assert.Equal(4, files);
        Assert.NotEmpty(steps);
        Assert.True(LibraryBackup.IsBackup(zipFile));
        Assert.False(File.Exists(zipFile + ".partial"));

        using (var zip = ZipFile.OpenRead(zipFile))
        {
            Assert.Equal(
                ["bibles/kjv.xml", "cantibeam-backup.json", "cantibeam.db", "media/images/sky.jpg", "settings.json"],
                zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
            using var reader = new StreamReader(zip.GetEntry("settings.json")!.Open());
            var settings = JsonNode.Parse(await reader.ReadToEndAsync(ct))!.AsObject();
            Assert.Equal("123", (string?)settings["ChurchCcliNumber"]);
            Assert.False(settings.ContainsKey("AiApiKeys"));
            Assert.False(settings.ContainsKey("mcpToken"));
            zip.GetEntry("cantibeam.db")!.ExtractToFile(Path.Combine(_dir, "restored.db"));
        }

        // The copied database opens on its own with the song in it.
        using var restored = new SongRepository(Path.Combine(_dir, "restored.db"));
        await restored.InitialiseAsync(ct);
        Assert.Equal(1, await restored.CountAsync(ct));

        // Unreadable settings are left out rather than copied with a secret in them.
        await File.WriteAllTextAsync(paths.SettingsFile, "{ broken", ct);
        await LibraryBackup.CreateAsync(paths, zipFile, cancellationToken: ct);
        using (var zip = ZipFile.OpenRead(zipFile))
        {
            using var reader = new StreamReader(zip.GetEntry("settings.json")!.Open());
            Assert.Equal("{}", await reader.ReadToEndAsync(ct));
        }

        await Assert.ThrowsAsync<IOException>(() => LibraryBackup.CreateAsync(paths, Path.Combine(paths.Root, "inside.zip"), cancellationToken: ct));
        Assert.False(LibraryBackup.IsBackup(paths.SettingsFile));
        Assert.False(LibraryBackup.IsBackup(Path.Combine(_dir, "missing.zip")));
        var notBackup = Path.Combine(_dir, "other.zip");
        using (ZipFile.Open(notBackup, ZipArchiveMode.Create))
        {
        }

        Assert.False(LibraryBackup.IsBackup(notBackup));
        await Assert.ThrowsAsync<ArgumentNullException>(() => LibraryBackup.CreateAsync(null!, zipFile, cancellationToken: ct));
    }

    [Fact]
    public async Task An_empty_data_folder_backs_up_to_just_the_manifest()
    {
        var paths = new AppPaths(Path.Combine(_dir, "empty"));
        var zipFile = Path.Combine(_dir, "empty.zip");
        Assert.Equal(0, await LibraryBackup.CreateAsync(paths, zipFile, cancellationToken: TestContext.Current.CancellationToken));
        Assert.True(LibraryBackup.IsBackup(zipFile));
    }

    private static IReadOnlyList<(string Title, string Lines)> Sections(string lyrics) =>
        [.. LyricsParser.Parse(lyrics).Select(s => (s.Title, string.Join('|', s.Lines.Zip(s.LineChords.Count == s.Lines.Count ? s.LineChords : s.Lines.Select(_ => string.Empty), (l, c) => c.TrimEnd() + "~" + l))))];

    private sealed class SyncProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }
}
