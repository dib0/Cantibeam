using Cantibeam.Core.Bible;
using Cantibeam.Core.Diagnostics;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Security;
using Cantibeam.Core.Settings;
using Cantibeam.Core.Storage;
using Cantibeam.Mcp;

namespace Cantibeam.Tests;

/// <summary>The error log, and the limits on what the AI may put in a schedule.</summary>
public sealed class LiveServiceSafetyTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-safety-").FullName;

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Error_log_appends_errors_to_a_dated_file()
    {
        var now = new DateTime(2026, 12, 9, 10, 30, 15, 123);
        var log = new ErrorLog(Path.Combine(_dir, "logs"), () => now);

        Assert.True(log.Write("UI", new InvalidOperationException("first")));
        now = now.AddMinutes(1);
        Assert.True(log.Write("Background task", new IOException("second")));

        Assert.Equal(Path.Combine(_dir, "logs", "cantibeam-2026-12-09.log"), log.CurrentFile);
        var text = File.ReadAllText(log.CurrentFile);
        Assert.Contains("2026-12-09 10:30:15.123 [UI] System.InvalidOperationException: first", text, StringComparison.Ordinal);
        Assert.Contains("2026-12-09 10:31:15.123 [Background task] System.IO.IOException: second", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Error_log_reports_a_file_it_cannot_write()
    {
        // The log folder is taken by a file: writing must fail quietly.
        var blocked = Path.Combine(_dir, "blocked");
        File.WriteAllText(blocked, "x");
        var log = new ErrorLog(blocked);

        Assert.False(log.Write("UI", new InvalidOperationException("lost")));
        log.RemoveOld();
    }

    [Fact]
    public void Error_log_removes_logs_older_than_30_days()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "logs")).FullName;
        foreach (var name in (string[])["cantibeam-2026-11-08.log", "cantibeam-2026-11-09.log", "cantibeam-2026-12-09.log", "cantibeam-notadate.log", "other.log"])
        {
            File.WriteAllText(Path.Combine(folder, name), "x");
        }

        new ErrorLog(folder, () => new DateTime(2026, 12, 9, 8, 0, 0)).RemoveOld();
        new ErrorLog(Path.Combine(_dir, "missing")).RemoveOld();

        Assert.Equal(
            ["cantibeam-2026-11-09.log", "cantibeam-2026-12-09.log", "cantibeam-notadate.log", "other.log"],
            Directory.GetFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("//server/share/picture.png", true)]
    [InlineData("C:/Pictures/picture.png", false)]
    [InlineData("/home/user/picture.png", false)]
    public void Network_paths_are_recognised(string path, bool expected)
    {
        if (!OperatingSystem.IsWindows() && path.StartsWith("C:", StringComparison.Ordinal))
        {
            return;
        }

        Assert.Equal(expected, ScheduleBuilder.IsNetworkPath(path));
    }

    [Fact]
    public void Backslash_unc_and_device_paths_are_network_paths()
    {
        var b = ((char)92).ToString();
        Assert.True(ScheduleBuilder.IsNetworkPath(b + b + "server" + b + "share" + b + "a.png"));
        Assert.True(ScheduleBuilder.IsNetworkPath(b + b + "?" + b + "UNC" + b + "server" + b + "a.png"));
        Assert.False(ScheduleBuilder.IsNetworkPath(b + "a.png"));
    }

    [Theory]
    [InlineData("song", true)]
    [InlineData(" Bible ", true)]
    [InlineData("passage", true)]
    [InlineData("text", true)]
    [InlineData("announcement", true)]
    [InlineData("countdown", true)]
    [InlineData("image", false)]
    [InlineData("presentation", false)]
    [InlineData(null, false)]
    public void Text_types_need_no_file(string? type, bool expected) =>
        Assert.Equal(expected, ScheduleBuilder.IsTextType(type));

    [Fact]
    public async Task Files_on_a_network_share_are_refused_before_they_are_touched()
    {
        using var songs = new SongRepository(Path.Combine(_dir, "db.sqlite"));
        await songs.InitialiseAsync(Ct);
        ScheduleItemSpec[] specs = [new() { Type = "image", Path = "//no-such-server.invalid/share/picture.png" }];

        var (schedule, errors) = await ScheduleBuilder.BuildAsync(specs, songs, () => Task.FromResult(new BibleLibrary()), [], new AppSettings(), Ct);

        Assert.Empty(schedule.Items);
        Assert.Equal(["Item 1 (image): files on a network share cannot be added; use a file on this computer."], errors);
    }

    [Fact]
    public async Task Without_files_only_songs_passages_text_and_countdowns_are_allowed()
    {
        using var songs = new SongRepository(Path.Combine(_dir, "db.sqlite"));
        await songs.InitialiseAsync(Ct);
        var picture = Path.Combine(_dir, "picture.png");
        File.WriteAllBytes(picture, [1]);
        ScheduleItemSpec[] specs =
        [
            new() { Type = "text", Title = "Welcome", Text = "Good morning" },
            new() { Type = "image", Path = picture },
            new() { Type = "video", Path = picture },
            new() { Type = "countdown", Minutes = 5 },
        ];

        var (schedule, errors) = await ScheduleBuilder.BuildAsync(specs, songs, () => Task.FromResult(new BibleLibrary()), [], new AppSettings(), allowFiles: false, Ct);

        Assert.Equal(
            [
                "Item 2 (image): type must be song, bible, text, countdown or overview.",
                "Item 3 (video): type must be song, bible, text, countdown or overview.",
            ],
            errors);
        Assert.Equal(2, schedule.Items.Count);

        // The MCP server, driven by the user's own assistant, may still add the picture.
        var (withFiles, none) = await ScheduleBuilder.BuildAsync(specs, songs, () => Task.FromResult(new BibleLibrary()), [], new AppSettings(), Ct);
        Assert.Empty(none);
        Assert.Equal(4, withFiles.Items.Count);
    }

    private async Task<string> ScheduleWithMediaAsync(int bytes)
    {
        var picture = Path.Combine(_dir, "big.png");
        await File.WriteAllBytesAsync(picture, new byte[bytes], Ct);
        var schedule = new Schedule();
        schedule.Items.Add(new ImageItem(picture));
        var path = Path.Combine(_dir, "media.cbschedule");
        await ScheduleFile.SaveAsync(schedule, path, embedMedia: true, Ct);
        return path;
    }

    [Fact]
    public async Task A_schedule_whose_media_are_too_large_in_all_is_refused_before_anything_is_unpacked()
    {
        var path = await ScheduleWithMediaAsync(4096);
        var media = Path.Combine(_dir, "embedded");

        var error = await Assert.ThrowsAsync<IOException>(() => ScheduleFile.LoadAsync(path, media, ArchiveLimits.Default with { MaxTotalBytes = 1024 }, Ct));

        Assert.Equal("Its media are 4 KB in all, more than the 1 KB Cantibeam accepts.", error.Message);
        Assert.False(Directory.Exists(media) && Directory.EnumerateFiles(media).Any());
    }

    [Fact]
    public async Task A_schedule_that_would_fill_the_disk_is_refused()
    {
        var path = await ScheduleWithMediaAsync(2048);

        var error = await Assert.ThrowsAsync<IOException>(() => ScheduleFile.LoadAsync(path, Path.Combine(_dir, "embedded"), ArchiveLimits.Default with { MinFreeBytes = long.MaxValue / 2 }, Ct));

        Assert.StartsWith("There is not enough free disk space: its media need 2 KB, and ", error.Message, StringComparison.Ordinal);
        var loaded = await ScheduleFile.LoadAsync(path, Path.Combine(_dir, "embedded"), Ct);
        Assert.StartsWith(Path.Combine(_dir, "embedded"), ((ImageItem)Assert.Single(loaded.Items)).Path, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1L, "1 KB")]
    [InlineData(5L * 1024 * 1024, "5.0 MB")]
    [InlineData(3L * 1024 * 1024 * 1024, "3.0 GB")]
    public void Sizes_read_well(long bytes, string expected) =>
        Assert.Equal(expected, SafeArchive.Size(bytes).Replace(',', '.'));
}
