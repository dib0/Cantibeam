using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;
using Cantibeam.Core.Storage;

namespace Cantibeam.Tests;

public sealed class StorageTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-test-").FullName;

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public async Task Saves_searches_and_deletes_songs()
    {
        var ct = TestContext.Current.CancellationToken;
        using var repo = new SongRepository(Path.Combine(_dir, "db.sqlite"));
        await repo.InitialiseAsync(ct);
        var id = await repo.SaveAsync(new Song { Title = "Amazing Grace", Author = "John Newton", Lyrics = "Verse 1\nHow sweet the sound" }, ct);
        await repo.SaveAsync(new Song { Title = "Café Song", Lyrics = "Résumé of grace" }, ct);

        Assert.Equal("Amazing Grace", (await repo.SearchAsync("amaz", cancellationToken: ct))[0].Title);
        Assert.Equal(2, (await repo.SearchAsync("grace", cancellationToken: ct)).Count);
        Assert.Single(await repo.SearchAsync("cafe", cancellationToken: ct)); // diacritics folded
        Assert.Empty(await repo.SearchAsync("\" OR 1=1 --", cancellationToken: ct));

        var song = (await repo.GetAsync(id, ct))!;
        song.Title = "Amazing Grace (My Chains)";
        await repo.SaveAsync(song, ct);
        Assert.Single(await repo.SearchAsync("chains", cancellationToken: ct));

        await repo.DeleteAsync(id, ct);
        Assert.Empty(await repo.SearchAsync("newton", cancellationToken: ct));
    }

    [Fact]
    public async Task Settings_from_older_versions_switch_from_system_to_light_theme_once()
    {
        var ct = TestContext.Current.CancellationToken;
        var file = Path.Combine(_dir, "settings.json");
        await File.WriteAllTextAsync(file, """{ "UiTheme": "System", "ChurchCcliNumber": "42" }""", ct);
        using var store = new Cantibeam.Core.Settings.SettingsStore(file);
        var settings = await store.LoadAsync(ct);
        Assert.Equal(Cantibeam.Core.Settings.UiTheme.Light, settings.UiTheme);
        Assert.Equal("42", settings.ChurchCcliNumber);

        // A user who chooses "follow system" again afterwards keeps that choice.
        settings.UiTheme = Cantibeam.Core.Settings.UiTheme.System;
        var id = Guid.NewGuid();
        settings.PortalSchedules.Add(new Cantibeam.Core.Settings.PortalScheduleLink { Path = file, Id = id, Version = 3, Title = "Evening", Date = new DateOnly(2026, 12, 17) });
        await store.SaveAsync(settings, ct);
        var loaded = await store.LoadAsync(ct);
        Assert.Equal(Cantibeam.Core.Settings.UiTheme.System, loaded.UiTheme);
        var link = Assert.Single(loaded.PortalSchedules);
        Assert.Equal((file, id, 3, "Evening", new DateOnly(2026, 12, 17)), (link.Path, link.Id, link.Version, link.Title, link.Date));
    }

    [Fact]
    public async Task The_mcp_token_is_never_stored_in_plain_text()
    {
        var ct = TestContext.Current.CancellationToken;
        var file = Path.Combine(_dir, "settings.json");
        await File.WriteAllTextAsync(file, """{ "SettingsVersion": 2, "McpEnabled": true, "McpToken": "old-plain-token" }""", ct);
        using var store = new Cantibeam.Core.Settings.SettingsStore(file);

        // An older plain token keeps working and is protected in the file at once.
        var settings = await store.LoadAsync(ct);
        Assert.Equal("old-plain-token", settings.McpTokenValue);
        Assert.DoesNotContain("old-plain-token", await File.ReadAllTextAsync(file, ct), StringComparison.Ordinal);

        settings.McpTokenValue = "new-token";
        await store.SaveAsync(settings, ct);
        Assert.DoesNotContain("new-token", await File.ReadAllTextAsync(file, ct), StringComparison.Ordinal);
        Assert.Equal("new-token", (await store.LoadAsync(ct)).McpTokenValue);
    }

    [Theory]
    [InlineData("hello world", "\"hello\"* \"world\"*")]
    [InlineData("\"; DROP TABLE songs; --", "\"DROP\"* \"TABLE\"* \"songs\"*")]
    [InlineData("   ", null)]
    public void Builds_safe_fts_queries(string input, string? expected) =>
        Assert.Equal(expected, SongRepository.BuildMatchExpression(input));

    [Fact]
    public async Task Import_is_idempotent_by_source_id()
    {
        var ct = TestContext.Current.CancellationToken;
        using var repo = new SongRepository(Path.Combine(_dir, "db.sqlite"));
        await repo.InitialiseAsync(ct);
        await repo.ImportAsync([(new Song { Title = "A" }, "x", "1")], cancellationToken: ct);
        await repo.ImportAsync([(new Song { Title = "A2" }, "x", "1"), (new Song { Title = "B" }, "x", "2")], cancellationToken: ct);
        var all = await repo.GetAllSummariesAsync(ct);
        Assert.Equal(["A2", "B"], all.Select(s => s.Title));
    }

    [Fact]
    public async Task Schedule_round_trips_with_embedded_media()
    {
        var ct = TestContext.Current.CancellationToken;
        var image = Path.Combine(_dir, "pic.png");
        await File.WriteAllBytesAsync(image, [1, 2, 3], ct);
        var schedule = new Schedule();
        schedule.Items.Add(new SongItem(new Song { Title = "S", Lyrics = "Verse 1\nx", Translations = { ["nl"] = "y" } }) { Translation = "nl", ThemeName = "Dark" });
        schedule.Items.Add(new BiblePassageItem("John 3:16", "KJV", [new PassageVerse(3, 16, "For God so loved")]));
        schedule.Items.Add(new ImageItem(image));
        schedule.Items.Add(new TextItem("Notice", "Welcome"));
        var file = Path.Combine(_dir, "s" + ScheduleFile.Extension);
        await ScheduleFile.SaveAsync(schedule, file, embedMedia: true, ct);

        var loaded = await ScheduleFile.LoadAsync(file, Path.Combine(_dir, "media"), ct);
        Assert.Equal(4, loaded.Items.Count);
        var song = Assert.IsType<SongItem>(loaded.Items[0]);
        Assert.Equal("nl", song.Translation);
        Assert.Equal("Dark", song.ThemeName);
        var img = Assert.IsType<ImageItem>(loaded.Items[2]);
        Assert.StartsWith(Path.Combine(_dir, "media"), img.Path, StringComparison.Ordinal);
        Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(img.Path, ct));
    }
}
