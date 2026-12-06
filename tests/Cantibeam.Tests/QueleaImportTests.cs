using System.IO.Compression;
using System.Text;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Settings;
using Cantibeam.Core.Storage;
using Cantibeam.Import.Quelea;

namespace Cantibeam.Tests;

public sealed class QueleaImportTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-quelea-").FullName;

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private static string Fixture(string variant) =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "quelea", variant, "database_new", "database_new");

    [Theory]
    [InlineData("checkpointed")]
    [InlineData("logonly")]
    public async Task Replays_log_on_top_of_script(string variant)
    {
        var content = await QueleaDatabaseReader.ReadAsync(Fixture(variant), TestContext.Current.CancellationToken);
        Assert.Empty(content.Warnings);
        var titles = content.Songs.Select(s => s.Song.Title).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["Amazing Grace", "Edge 'Case' Song", "I Surrender All (updated)", "Late Song"], titles);
    }

    [Fact]
    public async Task Maps_all_song_fields_theme_and_translations()
    {
        var content = await QueleaDatabaseReader.ReadAsync(Fixture("clean"), TestContext.Current.CancellationToken);
        var grace = content.Songs.Single(s => s.Song.Title == "Amazing Grace").Song;
        Assert.Equal("John Newton", grace.Author);
        Assert.Equal("22025", grace.Ccli);
        Assert.Equal("G", grace.Key);
        Assert.Equal("1779", grace.Year);
        Assert.Equal("Classic hymn", grace.Notes);
        Assert.Equal("V1 V2 V1", grace.Sequence);
        Assert.Equal("Blue Night", grace.ThemeName);
        Assert.Contains("\u2019Twas grace", grace.Lyrics, StringComparison.Ordinal);
        Assert.Equal(2, grace.Translations.Count);
        Assert.StartsWith("Couplet 1\nO grote God", grace.Translations["Nederlands"], StringComparison.Ordinal);
        Assert.Contains("Gro\u00DFer Gott", grace.Translations["Deutsch"], StringComparison.Ordinal);

        var edge = content.Songs.Single(s => s.Song.Title == "Edge 'Case' Song").Song;
        Assert.Equal("Caf\u00e9 \"Quote\" O'Brien", edge.Author);
        Assert.Contains("backslash \\ and 'quotes'", edge.Lyrics, StringComparison.Ordinal);
        Assert.EndsWith("\u20ac\U0001F600", edge.Lyrics, StringComparison.Ordinal);

        var theme = Assert.Single(content.Themes);
        Assert.Equal("Blue Night", theme.Name);
        Assert.Equal("Arial", theme.FontFamily);
        Assert.True(theme.Bold);
        Assert.Equal(Core.Themes.TextAlign.Left, theme.Alignment);
        Assert.Equal(Core.Themes.TextPosition.BottomCenter, theme.Position);
        Assert.Equal(new Core.Themes.ThemeColor(0, 0, 0x80), theme.BackgroundColor);
    }

    [Fact]
    public async Task Imports_a_whole_installation_twice_without_duplicates()
    {
        var ct = TestContext.Current.CancellationToken;
        var home = Path.Combine(_dir, ".quelea");
        Directory.CreateDirectory(Path.Combine(home, "database_new"));
        foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(Fixture("clean"))!))
        {
            File.Copy(file, Path.Combine(home, "database_new", Path.GetFileName(file)));
        }

        Directory.CreateDirectory(Path.Combine(home, "themes"));
        await File.WriteAllTextAsync(Path.Combine(home, "themes", "theme1.th"), "fontname:Arial$themename:From File$backgroundimage:bg.png", ct);
        Directory.CreateDirectory(Path.Combine(home, "img"));
        await File.WriteAllBytesAsync(Path.Combine(home, "img", "bg.png"), [9, 9], ct);
        Directory.CreateDirectory(Path.Combine(home, "bibles"));
        await File.WriteAllTextAsync(Path.Combine(home, "bibles", "kjv.xml"), "<XMLBIBLE/>", ct);
        // Global song theme: a path from another machine, found again in the themes folder by name.
        // Global Bible theme: an existing file outside the themes folder.
        var bibleTheme = Path.Combine(_dir, "elsewhere", "bible.th");
        Directory.CreateDirectory(Path.GetDirectoryName(bibleTheme)!);
        await File.WriteAllTextAsync(bibleTheme, "fontname:Georgia$themename:Bible Blue$backgroundcolour:0x000080ff", ct);
        static string Escape(string path) => path.Replace(@"\", @"\\").Replace(":", @"\:");
        await File.WriteAllTextAsync(Path.Combine(home, "quelea.properties"),
            "church.ccli.num=12345\ncapital.first=true\nmax.bible.verses=3\n"
            + "global.song.theme.file=" + Escape(@"C:\Users\old\.quelea\themes\theme1.th") + "\n"
            + "global.bible.theme.file=" + Escape(bibleTheme) + "\n"
            + "item.theme.override=false\n", ct);

        var install = QueleaInstallation.TryOpen(_dir);
        Assert.NotNull(install);

        var paths = new AppPaths(Path.Combine(_dir, "cantibeam"));
        paths.EnsureCreated();
        using var repo = new SongRepository(paths.DatabaseFile);
        await repo.InitialiseAsync(ct);
        var settings = new AppSettings();
        var importer = new QueleaImporter(repo, paths);

        var result = await importer.ImportAsync(install, new QueleaImportOptions(), settings, cancellationToken: ct);
        Assert.Equal(4, result.Songs);
        Assert.Equal(2, result.Themes);
        Assert.Equal(1, result.Bibles);
        Assert.Equal(1, result.MediaFiles);
        Assert.Equal("12345", settings.ChurchCcliNumber);
        Assert.True(settings.CapitaliseFirstLetter);
        Assert.Equal(3, settings.MaxVersesPerSlide);

        Assert.Equal("From File", settings.DefaultThemeName);
        Assert.Equal("Bible Blue", settings.DefaultBibleThemeName);
        Assert.False(settings.ItemThemesOverrideDefault);

        var themes = await repo.GetThemesAsync(ct);
        Assert.Contains(themes, t => t.Name == "Bible Blue" && t.FontFamily == "Georgia");
        var fromFile = themes.Single(t => t.Name == "From File");
        Assert.Equal(Path.Combine(paths.ImagesDirectory, "bg.png"), fromFile.BackgroundPath);

        await importer.ImportAsync(install, new QueleaImportOptions(), settings, cancellationToken: ct);
        Assert.Equal(4, await repo.CountAsync(ct));
        Assert.Single(await repo.SearchAsync("Nederlands grote", cancellationToken: ct).ContinueWith(_ => repo.SearchAsync("amazing", cancellationToken: ct), ct).Unwrap());
    }

    [Fact]
    public async Task Reads_quelea_schedule_and_contains_zip_slip()
    {
        var ct = TestContext.Current.CancellationToken;
        var qsch = Path.Combine(_dir, "service.qsch");
        var outside = Path.Combine(_dir, "pwned.txt");
        await using (var file = File.Create(qsch))
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
        {
            await using (var w = new StreamWriter(zip.CreateEntry("schedule.xml").Open(), Encoding.UTF8))
            {
                await w.WriteAsync("""
                    <schedule>
                      <song><title>Song A</title><author>Me</author><sequence></sequence>
                        <lyrics><section title="Verse 1" capitalise="true"><theme>fontname:Arial$themename:Sched</theme><lyrics>Line 1
                    Line 2
                    </lyrics></section><section title="Chorus"><lyrics>Refrain
                    </lyrics></section></lyrics>
                        <translation><name>NL</name><tlyrics>x</tlyrics></translation>
                        <translationoptions><lang>NL</lang><lyrics>Couplet 1
                    Regel</lyrics></translationoptions>
                      </song>
                      <passage summary="John 3:16" bible="KJV"><vers cnumber="3" vnumber="16">For God so loved</vers></passage>
                      <fileimage>C:\Users\x\.quelea\img\pic.png</fileimage>
                      <fileimagegroup><title>Holiday</title><files>C:\Users\x\.quelea\img\pic.png;C:\Users\x\.quelea\img\other.png;</files></fileimagegroup>
                      <timer>ignored</timer>
                    </schedule>
                    """);
            }

            await using (var s = zip.CreateEntry("resources/C:/Users/x/.quelea/img/pic.png").Open())
            {
                s.Write([1, 2, 3]);
            }

            await using (var s = zip.CreateEntry("resources/../../pwned.txt").Open())
            {
                s.Write([6, 6, 6]);
            }
        }

        var media = Path.Combine(_dir, "media");
        var (schedule, warnings) = await QueleaScheduleReader.ReadAsync(qsch, media, ct);
        Assert.False(File.Exists(outside));
        Assert.All(Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories).Where(f => f != qsch),
            f => Assert.StartsWith(media, f, StringComparison.Ordinal));

        Assert.Equal(4, schedule.Items.Count);
        var song = Assert.IsType<SongItem>(schedule.Items[0]);
        Assert.Equal("Verse 1\nLine 1\nLine 2\n\nChorus\nRefrain", song.Song.Lyrics);
        Assert.Equal("NL", song.Translation);
        Assert.Equal("Sched", song.ThemeName);
        Assert.Equal("Couplet 1\nRegel", song.Song.Translations["NL"]);
        var image = Assert.IsType<ImageItem>(schedule.Items[2]);
        Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(image.Path, ct));
        var group = Assert.IsType<ImageGroupItem>(schedule.Items[3]);
        Assert.Equal("Holiday", group.Title);
        Assert.Equal(2, group.Paths.Count);
        Assert.Equal(image.Path, group.Paths[0]);
        Assert.Contains(warnings, w => w.Contains("timer", StringComparison.Ordinal));
    }

    [Fact]
    public void Parses_java_properties()
    {
        var p = JavaPropertiesAccessor.Parse("# c\nkey\\ one = value\\u00e9\nmulti=a\\\n   b\n! bang\nempty\ncolon:x");
        Assert.Equal("value\u00e9", p["key one"]);
        Assert.Equal("ab", p["multi"]);
        Assert.Equal(string.Empty, p["empty"]);
        Assert.Equal("x", p["colon"]);
    }

    private static class JavaPropertiesAccessor
    {
        public static Dictionary<string, string> Parse(string s) => JavaProperties.Parse(s);
    }
}
