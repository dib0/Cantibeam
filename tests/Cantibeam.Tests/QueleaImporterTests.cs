using System.IO.Compression;
using System.Text;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Settings;
using Cantibeam.Core.Storage;
using Cantibeam.Core.Themes;
using Cantibeam.Import.Quelea;

namespace Cantibeam.Tests;

/// <summary>Quelea import edge cases: options, settings, missing or damaged files, hand-written databases.</summary>
public sealed class QueleaImporterTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-qimport-").FullName;

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Home => Path.Combine(_dir, ".quelea");

    private async Task<(QueleaImporter Importer, SongRepository Repository, AppPaths Paths)> ImporterAsync()
    {
        var paths = new AppPaths(Path.Combine(_dir, "cantibeam"));
        paths.EnsureCreated();
        var repository = new SongRepository(paths.DatabaseFile);
        await repository.InitialiseAsync(Ct);
        return (new QueleaImporter(repository, paths), repository, paths);
    }

    private async Task WriteAsync(string relative, string text)
    {
        var path = Path.Combine(Home, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, text, Ct);
    }

    // ---- Finding an installation ----

    [Fact]
    public async Task Discover_finds_home_snap_and_flatpak_folders()
    {
        var home = Path.Combine(_dir, "home");
        Directory.CreateDirectory(Path.Combine(home, ".quelea"));
        await File.WriteAllTextAsync(Path.Combine(home, ".quelea", "quelea.properties"), "a=b", Ct);
        var snap = Directory.CreateDirectory(Path.Combine(home, "snap", "quelea", "common", ".quelea", "database")).FullName;
        await File.WriteAllTextAsync(Path.Combine(snap, "database.log"), "", Ct);
        Directory.CreateDirectory(Path.Combine(home, ".var", "app", "org.quelea.Quelea", ".quelea")); // empty: not an installation

        var found = QueleaInstallation.Discover(home);

        Assert.Equal([Path.Combine(home, ".quelea"), Path.GetDirectoryName(snap)!], found.Select(i => i.Home));
        Assert.Null(found[0].DatabaseBasePath);
        Assert.Equal(Path.Combine(snap, "database"), found[1].DatabaseBasePath);
        Assert.False(found[1].IsLikelyRunning);

        await File.WriteAllTextAsync(Path.Combine(snap, "database.lck"), "", Ct);
        Assert.True(found[1].IsLikelyRunning);
        Assert.False(found[0].IsLikelyRunning);
    }

    [Fact]
    public void Discover_without_quelea_finds_nothing() =>
        Assert.Empty(QueleaInstallation.Discover(Path.Combine(_dir, "nobody")));

    [Fact]
    public void Try_open_refuses_folders_without_quelea()
    {
        Assert.Null(QueleaInstallation.TryOpen(""));
        Assert.Null(QueleaInstallation.TryOpen("   "));
        Assert.Null(QueleaInstallation.TryOpen(Path.Combine(_dir, "missing")));
        Assert.Null(QueleaInstallation.TryOpen(_dir));
    }

    [Fact]
    public async Task Try_open_accepts_the_quelea_folder_itself()
    {
        await WriteAsync("quelea.properties", "a=b");
        var install = QueleaInstallation.TryOpen(Home);
        Assert.Equal(Home, install?.Home);
        Assert.Equal(Path.Combine(Home, "img"), install!.ImagesDirectory);
        Assert.Equal(Path.Combine(Home, "vid"), install.VideosDirectory);
    }

    // ---- Importing ----

    [Fact]
    public async Task Without_a_database_the_import_warns_and_still_reports_progress()
    {
        await WriteAsync("quelea.properties", "church.ccli.num=1");
        var (importer, repository, _) = await ImporterAsync();
        using var _r = repository;
        var steps = new List<QueleaImportProgress>();

        var result = await importer.ImportAsync(QueleaInstallation.TryOpen(Home)!, new QueleaImportOptions { Media = false, Bibles = false, Themes = false, Settings = false }, null, new ListProgress(steps), Ct);

        Assert.Equal(["No Quelea song database was found."], result.Warnings);
        Assert.Equal(0, result.Songs);
        Assert.False(result.SettingsImported);
        Assert.Equal(new QueleaImportProgress("Done", 1, 1), steps[^1]);
        Assert.Equal("0 songs, 0 themes, 0 Bibles, 0 media files", result.ToString());
        Assert.Equal("1 songs, 2 themes, 3 Bibles, 4 media files, settings", new QueleaImportResult { Songs = 1, Themes = 2, Bibles = 3, MediaFiles = 4, SettingsImported = true }.ToString());
    }

    [Fact]
    public async Task Settings_are_only_imported_when_asked_and_given()
    {
        await WriteAsync("quelea.properties", "church.ccli.num=99");
        var (importer, repository, _) = await ImporterAsync();
        using var _r = repository;
        var install = QueleaInstallation.TryOpen(Home)!;
        var settings = new AppSettings();

        Assert.False((await importer.ImportAsync(install, new QueleaImportOptions { Settings = false }, settings, cancellationToken: Ct)).SettingsImported);
        Assert.False((await importer.ImportAsync(install, new QueleaImportOptions(), null, cancellationToken: Ct)).SettingsImported);
        Assert.NotEqual("99", settings.ChurchCcliNumber);

        Assert.True((await importer.ImportAsync(install, new QueleaImportOptions(), settings, cancellationToken: Ct)).SettingsImported);
        Assert.Equal("99", settings.ChurchCcliNumber);
        Assert.True(settings.ItemThemesOverrideDefault); // no global song theme: songs keep their own theme
    }

    [Fact]
    public void Quelea_properties_map_to_cantibeam_settings()
    {
        var settings = new AppSettings();
        QueleaImporter.ApplySettings(new Dictionary<string, string>
        {
            ["church.ccli.num"] = " 777 ",
            ["capital.first"] = "true",
            ["max.bible.verses"] = "4",
            ["max.font.size"] = "72.5",
            ["projector.screen"] = "1",
            ["stage.screen"] = "-1",
            ["default.bible"] = " KJV ",
            ["show.small.song.text"] = "false",
            ["use.fade"] = "false",
        }, settings);

        Assert.Equal("777", settings.ChurchCcliNumber);
        Assert.True(settings.CapitaliseFirstLetter);
        Assert.Equal(4, settings.MaxVersesPerSlide);
        Assert.Equal(72.5, settings.MaxFontSize);
        Assert.Equal(1, settings.ProjectorScreen);
        Assert.Equal(-2, settings.StageScreen); // Quelea's "none" is -1, Cantibeam's is -2
        Assert.Equal("KJV", settings.DefaultBible);
        Assert.False(settings.ShowSongFooter);
        Assert.Equal(0, settings.FadeMilliseconds);

        QueleaImporter.ApplySettings(new Dictionary<string, string> { ["stage.screen"] = "2" }, settings);
        Assert.Equal(2, settings.StageScreen);
    }

    [Fact]
    public void Quelea_properties_out_of_range_are_ignored()
    {
        var settings = new AppSettings();
        var defaults = new AppSettings();
        QueleaImporter.ApplySettings(new Dictionary<string, string>
        {
            ["church.ccli.num"] = " ",
            ["capital.first"] = "yes",
            ["max.bible.verses"] = "100",
            ["max.font.size"] = "8",
            ["projector.screen"] = "16",
            ["stage.screen"] = "-5",
            ["default.bible"] = "",
            ["show.small.song.text"] = "maybe",
            ["use.fade"] = "true",
        }, settings);

        Assert.Equal(defaults.ChurchCcliNumber, settings.ChurchCcliNumber);
        Assert.Equal(defaults.CapitaliseFirstLetter, settings.CapitaliseFirstLetter);
        Assert.Equal(defaults.MaxVersesPerSlide, settings.MaxVersesPerSlide);
        Assert.Equal(defaults.MaxFontSize, settings.MaxFontSize);
        Assert.Equal(defaults.ProjectorScreen, settings.ProjectorScreen);
        Assert.Equal(defaults.StageScreen, settings.StageScreen);
        Assert.Equal(defaults.DefaultBible, settings.DefaultBible);
        Assert.Equal(defaults.ShowSongFooter, settings.ShowSongFooter);
        Assert.Equal(defaults.FadeMilliseconds, settings.FadeMilliseconds);
    }

    [Fact]
    public async Task Missing_or_wrong_global_theme_files_are_reported()
    {
        await WriteAsync("notatheme.txt", "fontname:Arial$themename:Wrong");
        static string Escape(string path) => path.Replace(@"\", @"\\", StringComparison.Ordinal).Replace(":", @"\:", StringComparison.Ordinal);
        await WriteAsync("quelea.properties",
            "global.song.theme.file=" + Escape(Path.Combine(Home, "notatheme.txt")) + "\n"
            + "global.bible.theme.file=" + Escape(@"C:\gone\missing.th") + "\n"
            + "item.theme.override=true\n");
        var (importer, repository, _) = await ImporterAsync();
        using var _r = repository;
        var settings = new AppSettings();

        var result = await importer.ImportAsync(QueleaInstallation.TryOpen(Home)!, new QueleaImportOptions { Songs = false }, settings, cancellationToken: Ct);

        Assert.Equal(
            ["Skipped Quelea default theme notatheme.txt: not a theme file or too large.", @"Quelea's default theme file C:\gone\missing.th was not found."],
            result.Warnings);
        Assert.Equal(new AppSettings().DefaultThemeName, settings.DefaultThemeName);
        Assert.Equal(new AppSettings().DefaultBibleThemeName, settings.DefaultBibleThemeName);
        Assert.True(settings.ItemThemesOverrideDefault);
        Assert.Empty(await repository.GetThemesAsync(Ct));
    }

    [Fact]
    public async Task A_global_song_theme_without_override_makes_it_the_rule()
    {
        await WriteAsync(Path.Combine("themes", "main.th"), "fontname:Arial$themename:Main$backgroundimage:C:\\elsewhere\\unknown.png");
        await WriteAsync("quelea.properties", "global.song.theme.file=main.th\n");
        var (importer, repository, _) = await ImporterAsync();
        using var _r = repository;
        var settings = new AppSettings();

        await importer.ImportAsync(QueleaInstallation.TryOpen(Home)!, new QueleaImportOptions { Songs = false }, settings, cancellationToken: Ct);

        Assert.Equal("Main", settings.DefaultThemeName);
        Assert.False(settings.ItemThemesOverrideDefault);
        var theme = Assert.Single(await repository.GetThemesAsync(Ct));
        Assert.Equal(@"C:\elsewhere\unknown.png", theme.BackgroundPath); // not among the copied media, so left as it was
    }

    [Fact]
    public async Task Oversized_theme_files_and_duplicate_names_are_skipped()
    {
        await WriteAsync(Path.Combine("themes", "big.th"), "themename:Big$fontname:" + new string('x', 70 * 1024));
        await WriteAsync(Path.Combine("themes", "a.th"), "themename:Same$fontname:Arial");
        await WriteAsync(Path.Combine("themes", "b.th"), "themename:same$fontname:Georgia");
        await WriteAsync(Path.Combine("themes", "readme.txt"), "not a theme");
        await WriteAsync("quelea.properties", "a=b");
        var (importer, repository, _) = await ImporterAsync();
        using var _r = repository;

        var result = await importer.ImportAsync(QueleaInstallation.TryOpen(Home)!, new QueleaImportOptions { Songs = false, Settings = false }, null, cancellationToken: Ct);

        Assert.Equal(["Skipped oversized theme file big.th."], result.Warnings);
        Assert.Equal(1, result.Themes);
        Assert.Equal("Arial", Assert.Single(await repository.GetThemesAsync(Ct)).FontFamily);
    }

    [Fact]
    public async Task Media_already_copied_is_not_copied_again_and_locked_files_are_reported()
    {
        await WriteAsync(Path.Combine("img", "same.png"), "12345");
        await WriteAsync(Path.Combine("img", "locked.png"), "new content");
        await WriteAsync(Path.Combine("vid", "clip.mp4"), "video");
        await WriteAsync(Path.Combine("bibles", "kjv.xml"), "<XMLBIBLE/>");
        await WriteAsync(Path.Combine("bibles", "notes.txt"), "not a Bible");
        await WriteAsync("quelea.properties", "a=b");
        var (importer, repository, paths) = await ImporterAsync();
        using var _r = repository;
        await File.WriteAllTextAsync(Path.Combine(paths.ImagesDirectory, "same.png"), "54321", Ct); // same length: taken as the same file
        await File.WriteAllTextAsync(Path.Combine(paths.ImagesDirectory, "locked.png"), "old", Ct);

        QueleaImportResult result;
        await using (new FileStream(Path.Combine(paths.ImagesDirectory, "locked.png"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            result = await importer.ImportAsync(QueleaInstallation.TryOpen(Home)!, new QueleaImportOptions { Songs = false, Themes = false, Settings = false }, null, cancellationToken: Ct);
        }

        Assert.Equal(1, result.MediaFiles); // clip.mp4
        Assert.Equal(1, result.Bibles);
        Assert.StartsWith("Could not copy locked.png: ", Assert.Single(result.Warnings), StringComparison.Ordinal);
        Assert.Equal("54321", await File.ReadAllTextAsync(Path.Combine(paths.ImagesDirectory, "same.png"), Ct));
        Assert.Equal("video", await File.ReadAllTextAsync(Path.Combine(paths.VideosDirectory, "clip.mp4"), Ct));
        Assert.False(File.Exists(Path.Combine(paths.BiblesDirectory, "notes.txt")));
    }

    // ---- Hand-written song databases ----

    [Fact]
    public async Task Themes_and_shadows_map_with_sensible_fallbacks()
    {
        var basePath = await DatabaseAsync("""
            CREATE MEMORY TABLE PUBLIC.TEXTSHADOW(ID BIGINT,OFFSETX DOUBLE,OFFSETY DOUBLE,RADIUS DOUBLE,SHADOWCOLOR VARCHAR(10),"use" BOOLEAN)
            INSERT INTO TEXTSHADOW VALUES(NULL,1.0E0,1.0E0,1.0E0,'0x000000ff',TRUE)
            INSERT INTO TEXTSHADOW VALUES(2,5.0E0,6.0E0,NULL,'nonsense',FALSE)
            CREATE MEMORY TABLE PUBLIC.THEME(ID BIGINT,NAME VARCHAR(10),BACKGROUNDIMAGE VARCHAR(10),BACKGROUNDVID VARCHAR(10),TEXTSHADOW_ID BIGINT,TEXTPOSITION INT,TEXTALIGNMENT INT)
            INSERT INTO THEME VALUES(NULL,'Skipped',NULL,NULL,NULL,NULL,NULL)
            INSERT INTO THEME VALUES(1,'','bg.png',NULL,2,99,-5)
            INSERT INTO THEME VALUES(2,'Video','bg.png','clip.mp4',7,NULL,NULL)
            INSERT INTO THEME VALUES(3,'VIDEO',NULL,NULL,NULL,NULL,NULL)
            """);

        var content = await QueleaDatabaseReader.ReadAsync(basePath, Ct);

        Assert.Equal(["No songs table found in the Quelea database."], content.Warnings);
        Assert.Empty(content.Songs);
        Assert.Equal(2, content.Themes.Count);
        var imported = content.Themes[0];
        Assert.Equal("Imported theme", imported.Name);
        Assert.Equal((BackgroundKind.Image, "bg.png"), (imported.BackgroundKind, imported.BackgroundPath));
        Assert.Equal(new TextShadow { OffsetX = 5, OffsetY = 6, Radius = 2, Enabled = false }, imported.Shadow);
        Assert.Equal(TextPosition.BottomRight, imported.Position);
        Assert.Equal(TextAlign.Left, imported.Alignment);
        Assert.Equal(Theme.Default.FontFamily, imported.FontFamily);

        var video = content.Themes[1];
        Assert.Equal("Video", video.Name);
        Assert.Equal((BackgroundKind.Video, "clip.mp4"), (video.BackgroundKind, video.BackgroundPath));
        Assert.Equal(new TextShadow(), video.Shadow); // shadow 7 does not exist
        Assert.Equal(TextPosition.Default, video.Position);
        Assert.Equal(TextAlign.Center, video.Alignment);
    }

    [Fact]
    public async Task Songs_need_an_id_and_title_and_bad_translations_are_reported()
    {
        var translations = Convert.ToHexString(JavaStream.Map(("Deutsch", "Gnade")));
        var basePath = await DatabaseAsync($$"""
            CREATE MEMORY TABLE PUBLIC.SONGS(ID BIGINT,TITLE VARCHAR(10),LYRICS VARCHAR(10),TRANSLATIONS VARBINARY(100),THEME_ID BIGINT)
            INSERT INTO SONGS VALUES(NULL,'No id','x',NULL,NULL)
            INSERT INTO SONGS VALUES(1,'','x',NULL,NULL)
            INSERT INTO SONGS VALUES(2,'Hex','Line 1\u000d\u000aLine 2',X'{{translations}}',5)
            INSERT INTO SONGS VALUES(3,'Broken','x',X'00',NULL)
            INSERT INTO SONGS VALUES(4,'Lob','x',99,NULL)
            """);

        var content = await QueleaDatabaseReader.ReadAsync(basePath, Ct);

        Assert.Equal(["Could not read translations of \"Broken\".", "Could not read translations of \"Lob\"."], content.Warnings);
        Assert.Equal(["2", "3", "4"], content.Songs.Select(s => s.SourceId));
        var hex = content.Songs[0].Song;
        Assert.Equal("Line 1\nLine 2", hex.Lyrics);
        Assert.Equal("Gnade", hex.Translations["Deutsch"]);
        Assert.Null(hex.ThemeName); // theme 5 does not exist
        Assert.Equal(string.Empty, hex.Author); // no such column
    }

    // ---- Schedules ----

    [Fact]
    public async Task Schedules_need_a_schedule_xml()
    {
        var path = await ScheduleAsync(zip => zip.CreateEntry("other.xml"));
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => QueleaScheduleReader.ReadAsync(path, Path.Combine(_dir, "media"), Ct));
        Assert.Equal("Not a Quelea schedule: schedule.xml is missing.", error.Message);
    }

    [Fact]
    public async Task Schedules_with_too_many_entries_are_refused()
    {
        var path = await ScheduleAsync(zip =>
        {
            for (var i = 0; i <= 10_000; i++)
            {
                zip.CreateEntry($"e{i}");
            }
        });
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => QueleaScheduleReader.ReadAsync(path, Path.Combine(_dir, "media"), Ct));
        Assert.Equal("Schedule has too many entries.", error.Message);
    }

    [Fact]
    public async Task Schedule_videos_symlinks_and_empty_items()
    {
        var path = await ScheduleAsync(zip =>
        {
            WriteEntry(zip, "schedule.xml", """
                <schedule>
                  <filevideo>/home/x/.quelea/vid/clip.mp4</filevideo>
                  <filevideo>C:\Videos\notincluded.mp4</filevideo>
                  <passage summary="John 3:16" bible="KJV"><vers cnumber="3" vnumber="16">  </vers></passage>
                  <fileimagegroup><title></title><files>;</files></fileimagegroup>
                  <fileimagegroup><files>/pictures/Trip/a.png;/pictures/Trip/b.png</files></fileimagegroup>
                </schedule>
                """);
            WriteEntry(zip, "resources/home/x/.quelea/vid/clip.mp4", "video");
            var link = zip.CreateEntry("resources/etc/passwd");
            link.ExternalAttributes = unchecked((int)(0xA1FFu << 16));
            using (var s = link.Open())
            {
                s.Write("target"u8);
            }
        });

        var (schedule, warnings) = await QueleaScheduleReader.ReadAsync(path, Path.Combine(_dir, "media"), Ct);

        Assert.Equal(
            ["Archive entry 'resources/etc/passwd' is a symbolic link.", "Skipped unsupported schedule item <passage>.", "Skipped unsupported schedule item <fileimagegroup>."],
            warnings);
        Assert.Equal(3, schedule.Items.Count);
        var extracted = Assert.IsType<VideoItem>(schedule.Items[0]);
        Assert.StartsWith(Path.Combine(_dir, "media"), extracted.Path, StringComparison.Ordinal);
        Assert.Equal("video", await File.ReadAllTextAsync(extracted.Path, Ct));
        Assert.Equal(@"C:\Videos\notincluded.mp4", Assert.IsType<VideoItem>(schedule.Items[1]).Path);
        var group = Assert.IsType<ImageGroupItem>(schedule.Items[2]);
        Assert.Equal("Trip", group.Title);
        Assert.True(schedule.IsModified);
    }

    [Fact]
    public void Java_property_escapes_become_control_characters() =>
        Assert.Equal("1\t2\n3\r4\f5\\", Cantibeam.Import.Quelea.JavaProperties.Parse(@"a=1\t2\n3\r4\f5\\")["a"]);

    private async Task<string> DatabaseAsync(string script)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "db")).FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "database_new.script"), script, Ct);
        return Path.Combine(folder, "database_new");
    }

    private async Task<string> ScheduleAsync(Action<ZipArchive> fill)
    {
        var path = Path.Combine(_dir, "service.qsch");
        await using (var file = File.Create(path))
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
        {
            fill(zip);
        }

        return path;
    }

    private static void WriteEntry(ZipArchive zip, string name, string text)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
        writer.Write(text);
    }

    private sealed class ListProgress(List<QueleaImportProgress> steps) : IProgress<QueleaImportProgress>
    {
        public void Report(QueleaImportProgress value) => steps.Add(value);
    }
}
