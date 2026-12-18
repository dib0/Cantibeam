using System.IO.Compression;
using System.Text;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Security;
using Cantibeam.Core.Settings;
using Cantibeam.Core.Songs;
using Cantibeam.Core.Storage;
using Cantibeam.Core.Themes;

namespace Cantibeam.Tests;

/// <summary>Files Cantibeam keeps: settings, data folders, the song database, schedule files and archives.</summary>
public sealed class PersistenceTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-persist-").FullName;

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- Settings ----

    [Fact]
    public async Task Without_a_settings_file_the_defaults_are_used_and_nothing_is_written()
    {
        var file = Path.Combine(_dir, "settings.json");
        using var store = new SettingsStore(file);

        var settings = await store.LoadAsync(Ct);

        Assert.Equal(new AppSettings().UiTheme, settings.UiTheme);
        Assert.False(settings.Migrate()); // already up to date
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task A_damaged_settings_file_is_kept_aside_and_the_defaults_are_used()
    {
        var file = Path.Combine(_dir, "settings.json");
        await File.WriteAllTextAsync(file, "{ \"ChurchCcliNumber\": ", Ct);
        using var store = new SettingsStore(file);

        var settings = await store.LoadAsync(Ct);

        Assert.Equal(new AppSettings().ChurchCcliNumber, settings.ChurchCcliNumber);
        Assert.Equal("{ \"ChurchCcliNumber\": ", await File.ReadAllTextAsync(file + ".broken", Ct));
        Assert.Equal(["*"], store.UnreadSettings);
    }

    [Fact]
    public async Task A_value_this_version_does_not_know_resets_only_that_setting()
    {
        // Written by a newer Cantibeam: an unknown theme and a shortcut table of the wrong shape.
        var file = Path.Combine(_dir, "settings.json");
        var text = """{ "ChurchCcliNumber": "4242", "uitheme": "Neon", "Shortcuts": [1, 2], "StageShowChords": true }""";
        await File.WriteAllTextAsync(file, text, Ct);
        using var store = new SettingsStore(file);

        var settings = await store.LoadAsync(Ct);

        Assert.Equal("4242", settings.ChurchCcliNumber);
        Assert.True(settings.StageShowChords);
        Assert.Equal(new AppSettings().UiTheme, settings.UiTheme);
        Assert.Equal(["uitheme", "Shortcuts"], store.UnreadSettings);
        Assert.Equal(text, await File.ReadAllTextAsync(file + ".broken", Ct));

        // A file that reads well clears the report.
        await store.SaveAsync(settings, Ct);
        await store.LoadAsync(Ct);
        Assert.Empty(store.UnreadSettings);
    }

    [Theory]
    [InlineData("$.UiTheme", "UiTheme")]
    [InlineData("$.Shortcuts.next", "Shortcuts")]
    [InlineData("$.AiApiKeys['Open AI']", "AiApiKeys")]
    [InlineData("$['Odd name'].x", "Odd name")]
    [InlineData("$['unterminated", null)]
    [InlineData("$", null)]
    [InlineData(null, null)]
    public void The_setting_a_read_error_is_in_comes_from_its_path(string? path, string? name) =>
        Assert.Equal(name, SettingsStore.TopLevelName(path));

    // ---- Data folders ----

    [Fact]
    public void Data_folders_follow_cantibeam_home_and_are_created_on_request()
    {
        var previous = Environment.GetEnvironmentVariable("CANTIBEAM_HOME");
        try
        {
            Environment.SetEnvironmentVariable("CANTIBEAM_HOME", Path.Combine(_dir, "home", "..", "data"));
            var paths = AppPaths.Resolve();
            Assert.Equal(Path.Combine(_dir, "data"), paths.Root);
            Assert.Equal(Path.Combine(_dir, "data", "cache"), paths.CacheDirectory);
            Assert.Equal(Path.Combine(_dir, "data", "settings.json"), paths.SettingsFile);

            paths.EnsureCreated();
            Assert.All(
                [paths.BiblesDirectory, paths.ImagesDirectory, paths.VideosDirectory, paths.SchedulesDirectory, paths.LogsDirectory, paths.RecoveryDirectory],
                d => Assert.True(Directory.Exists(d), d));

            Environment.SetEnvironmentVariable("CANTIBEAM_HOME", null);
            var standard = AppPaths.Resolve();
            Assert.Equal("Cantibeam", Path.GetFileName(standard.Root));
        }
        finally
        {
            Environment.SetEnvironmentVariable("CANTIBEAM_HOME", previous);
        }
    }

    // ---- Song database ----

    [Fact]
    public async Task Themes_can_be_deleted_by_name()
    {
        using var repo = new SongRepository(Path.Combine(_dir, "db.sqlite"));
        await repo.InitialiseAsync(Ct);
        await repo.SaveThemeAsync(Theme.Default with { Name = "Keep" }, Ct);
        await repo.SaveThemeAsync(Theme.Default with { Name = "Drop" }, Ct);

        await repo.DeleteThemeAsync("Drop", Ct);
        await repo.DeleteThemeAsync("Never existed", Ct);

        Assert.Equal(["Keep"], (await repo.GetThemesAsync(Ct)).Select(t => t.Name));
    }

    [Fact]
    public async Task Large_imports_report_progress_every_fifty_songs()
    {
        using var repo = new SongRepository(Path.Combine(_dir, "db.sqlite"));
        await repo.InitialiseAsync(Ct);
        var steps = new List<int>();

        var count = await repo.ImportAsync(
            Enumerable.Range(1, 120).Select(i => (new Song { Title = $"Song {i}", Lyrics = "x" }, "test", i.ToString(System.Globalization.CultureInfo.InvariantCulture))),
            new ListProgress(steps),
            Ct);

        Assert.Equal(120, count);
        Assert.Equal(120, await repo.CountAsync(Ct));
        Assert.Equal([50, 100], steps.Take(2));
    }

    [Fact]
    public async Task Saving_a_song_that_was_deleted_meanwhile_is_refused()
    {
        using var repo = new SongRepository(Path.Combine(_dir, "db.sqlite"));
        await repo.InitialiseAsync(Ct);
        var song = new Song { Title = "Gone", Lyrics = "x" };
        await repo.SaveAsync(song, Ct);
        await repo.DeleteAsync(song.Id, Ct);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => repo.SaveAsync(song, Ct));

        Assert.Equal($"Song {song.Id} no longer exists.", error.Message);
    }

    [Fact]
    public void Song_summaries_show_the_author_when_known()
    {
        Assert.Equal("Grace - Newton", new SongSummary(1, "Grace", "Newton").ToString());
        Assert.Equal("Grace", new SongSummary(1, "Grace", string.Empty).ToString());
    }

    [Fact]
    public void Very_long_searches_are_cut_short()
    {
        var expression = SongRepository.BuildMatchExpression(string.Join(' ', Enumerable.Repeat("word", 1000)))!;
        Assert.InRange(expression.Length, 1000, 1100);
        Assert.StartsWith("\"word\"* \"word\"*", expression, StringComparison.Ordinal);
    }

    // ---- Schedule files ----

    [Fact]
    public async Task A_recovery_copy_keeps_media_where_they_are_and_leaves_the_schedule_alone()
    {
        var picture = Path.Combine(_dir, "pic.png");
        await File.WriteAllBytesAsync(picture, [1], Ct);
        var schedule = new Schedule { FilePath = "original.cbschedule", IsModified = true };
        schedule.Items.Add(new ImageItem(picture));
        schedule.Items.Add(new CountdownItem("Start", new CountdownSpec { Until = new TimeOnly(10, 0), Text = "Soon", FinishedText = "Now" }));
        var copy = Path.Combine(_dir, "recovery.cbschedule");

        await ScheduleFile.WriteRecoveryCopyAsync(schedule, copy, Ct);
        var loaded = await ScheduleFile.LoadAsync(copy, Path.Combine(_dir, "media"), Ct);

        Assert.Equal("original.cbschedule", schedule.FilePath);
        Assert.True(schedule.IsModified);
        Assert.Equal(picture, Assert.IsType<ImageItem>(loaded.Items[0]).Path);
        var countdown = Assert.IsType<CountdownItem>(loaded.Items[1]);
        Assert.Equal(new CountdownSpec { Until = new TimeOnly(10, 0), Text = "Soon", FinishedText = "Now" }, countdown.Spec);
    }

    [Fact]
    public async Task Embedding_skips_media_that_no_longer_exist()
    {
        var schedule = new Schedule();
        var missing = Path.Combine(_dir, "gone.png");
        schedule.Items.Add(new ImageItem(missing));
        var file = Path.Combine(_dir, "s.cbschedule");

        await ScheduleFile.SaveAsync(schedule, file, embedMedia: true, Ct);

        using (var zip = ZipFile.OpenRead(file))
        {
            Assert.Equal(["schedule.json"], zip.Entries.Select(e => e.FullName));
        }

        Assert.Equal(missing, Assert.IsType<ImageItem>((await ScheduleFile.LoadAsync(file, Path.Combine(_dir, "media"), Ct)).Items[0]).Path);
    }

    [Fact]
    public async Task Unknown_item_types_cannot_be_saved()
    {
        var schedule = new Schedule();
        schedule.Items.Add(new HomeMadeItem());
        var error = await Assert.ThrowsAsync<NotSupportedException>(() => ScheduleFile.SaveAsync(schedule, Path.Combine(_dir, "x.cbschedule"), embedMedia: false, Ct));
        Assert.Equal(nameof(HomeMadeItem), error.Message);
    }

    [Fact]
    public async Task Schedules_from_a_newer_version_or_with_too_many_entries_are_refused()
    {
        var newer = Path.Combine(_dir, "newer.cbschedule");
        using (var zip = ZipFile.Open(newer, ZipArchiveMode.Create))
        {
            using var writer = new StreamWriter(zip.CreateEntry("schedule.json").Open(), new UTF8Encoding(false));
            writer.Write("""{"version":9,"items":[]}""");
        }

        var tooNew = await Assert.ThrowsAsync<InvalidDataException>(() => ScheduleFile.LoadAsync(newer, _dir, Ct));
        Assert.Equal("Schedule was saved by a newer Cantibeam (format 9).", tooNew.Message);

        var noItems = Path.Combine(_dir, "noitems.cbschedule");
        using (var zip = ZipFile.Open(noItems, ZipArchiveMode.Create))
        {
            using var writer = new StreamWriter(zip.CreateEntry("schedule.json").Open(), new UTF8Encoding(false));
            writer.Write("""{"version":1}""");
        }

        var empty = await Assert.ThrowsAsync<InvalidDataException>(() => ScheduleFile.LoadAsync(noItems, _dir, Ct));
        Assert.Equal("Schedule file is empty.", empty.Message);

        var crowded = Path.Combine(_dir, "crowded.cbschedule");
        using (var zip = ZipFile.Open(crowded, ZipArchiveMode.Create))
        {
            for (var i = 0; i <= ArchiveLimits.Default.MaxEntries; i++)
            {
                zip.CreateEntry($"e{i}");
            }
        }

        var tooMany = await Assert.ThrowsAsync<InvalidDataException>(() => ScheduleFile.LoadAsync(crowded, _dir, Ct));
        Assert.Equal("Schedule file has too many entries.", tooMany.Message);
    }

    // ---- Archives ----

    [Theory]
    [InlineData("")]
    [InlineData("a\0b")]
    [InlineData("/etc/passwd")]
    [InlineData("C:/Windows/win.ini")]
    [InlineData("media/../../evil.txt")]
    [InlineData("media/trailing.")]
    [InlineData("//")]
    public void Unsafe_entry_names_resolve_to_nothing(string name) =>
        Assert.Null(SafeArchive.ResolveEntryPath(_dir, name));

    [Fact]
    public void Safe_entry_names_stay_inside_the_folder() =>
        Assert.Equal(Path.Combine(_dir, "media", "a.png"), SafeArchive.ResolveEntryPath(_dir, @"media\a.png"));

    [Fact]
    public void Oversized_and_suspiciously_compressed_entries_are_refused()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var big = zip.CreateEntry("zeros.bin", CompressionLevel.Optimal).Open())
            {
                big.Write(new byte[2 * 1024 * 1024]);
            }

            using (var small = zip.CreateEntry("small.bin", CompressionLevel.NoCompression).Open())
            {
                small.Write(new byte[100]);
            }
        }

        stream.Position = 0;
        using var read = new ZipArchive(stream, ZipArchiveMode.Read);
        var bomb = Assert.Throws<InvalidDataException>(() => SafeArchive.ValidateEntry(read.GetEntry("zeros.bin")!, ArchiveLimits.Default));
        Assert.Equal("Archive entry 'zeros.bin' has a suspicious compression ratio.", bomb.Message);
        var large = Assert.Throws<InvalidDataException>(() => SafeArchive.ValidateEntry(read.GetEntry("small.bin")!, ArchiveLimits.Default with { MaxEntryBytes = 99 }));
        Assert.Equal("Archive entry 'small.bin' is too large.", large.Message);
        SafeArchive.ValidateEntry(read.GetEntry("small.bin")!, ArchiveLimits.Default);
    }

    // ---- Notices ----

    [Fact]
    public void Notices_describe_their_progress_and_can_be_removed_or_cleared()
    {
        var board = new NoticeBoard();
        var changes = 0;
        board.Changed += (_, _) => changes++;
        var first = board.Add("First", 2);
        var second = board.Add(" Second\r\nline ", 0);
        var third = board.Add("Third", 1);

        Assert.Equal("Second line", second.Text);
        Assert.Equal("First  (0/2)", first.ToString());
        Assert.Equal("Second line  (until removed)", second.Summary);

        board.CompletePass(first); // now the second is current
        Assert.Same(second, board.Current);
        board.Remove(first); // removing one before the current keeps the current
        Assert.Same(second, board.Current);
        board.Remove(first); // already gone: nothing happens
        board.Remove(second); // the current was last-but-one: the next takes over
        Assert.Same(third, board.Current);

        var before = changes;
        board.Clear();
        Assert.Empty(board.Notices);
        Assert.Null(board.Current);
        Assert.Equal(before + 1, changes);
        Assert.Throws<ArgumentException>(() => board.Add(" ", 1));
    }

    private sealed class HomeMadeItem : ScheduleItem
    {
        public override ScheduleItemKind Kind => ScheduleItemKind.Text;

        public override string Title => "Home made";

        public override IReadOnlyList<Slide> BuildSlides(SlideOptions options) => [];
    }

    private sealed class ListProgress(List<int> steps) : IProgress<int>
    {
        public void Report(int value) => steps.Add(value);
    }
}
