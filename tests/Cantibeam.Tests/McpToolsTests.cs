using System.IO.Compression;
using System.Text;
using Cantibeam.Ai;
using Cantibeam.Core.Bible;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Settings;
using Cantibeam.Core.Songs;
using Cantibeam.Core.Storage;
using Cantibeam.Core.Themes;
using Cantibeam.Mcp;
using ModelContextProtocol;

namespace Cantibeam.Tests;

/// <summary>The MCP tools called directly, as the server and the in-app assistant call them.</summary>
public sealed class McpToolsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-mcptools-").FullName;
    private readonly AppSettings _settings = new();
    private SongRepository? _songs;
    private BibleLibrary _bibles = new();

    public void Dispose()
    {
        _songs?.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<CantibeamTools> ToolsAsync()
    {
        _songs = new SongRepository(Path.Combine(_dir, "db.sqlite"));
        await _songs.InitialiseAsync(Ct);
        return new CantibeamTools(Library());
    }

    private CantibeamLibrary Library() => new(new AppPaths(_dir), _songs!, () => Task.FromResult(_bibles), () => _settings);

    private async Task LoadBiblesAsync()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "bibles")).FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "kjv.xml"), """
            <?xml version="1.0" encoding="utf-8"?>
            <XMLBIBLE biblename="King James">
              <BIBLEBOOK bnumber="43" bname="John">
                <CHAPTER cnumber="3"><VERS vnumber="16">For God so loved the world</VERS><VERS vnumber="17">For God sent not his Son</VERS></CHAPTER>
              </BIBLEBOOK>
            </XMLBIBLE>
            """, Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "sv.xml"), """
            <?xml version="1.0" encoding="utf-8"?>
            <XMLBIBLE biblename="Statenvertaling">
              <BIBLEBOOK bnumber="43" bname="Johannes">
                <CHAPTER cnumber="3"><VERS vnumber="16">Want alzo lief heeft God de wereld gehad</VERS></CHAPTER>
              </BIBLEBOOK>
            </XMLBIBLE>
            """, Ct);
        _bibles = new BibleLibrary();
        Assert.Empty(await _bibles.LoadDirectoryAsync(folder, Ct));
    }

    // ---- Songs ----

    [Fact]
    public async Task Add_song_trims_the_fields_and_get_song_returns_them()
    {
        var tools = await ToolsAsync();

        var added = await tools.AddSong("  Be Thou My Vision ", "Verse 1\r\nBe Thou my vision\r\n\r\n", " Dallan Forgaill ", " 12345 ", " Public domain ", Ct);

        Assert.True(added.Id > 0);
        Assert.Equal("Be Thou My Vision", added.Title);
        Assert.Equal("Verse 1\nBe Thou my vision", added.Lyrics);
        Assert.Equal("Dallan Forgaill", added.Author);
        Assert.Equal("12345", added.Ccli);
        Assert.Equal("Public domain", added.Copyright);
        Assert.Empty(added.Translations);

        var fetched = await tools.GetSong(added.Id, Ct);
        Assert.Equal(added with { Translations = fetched.Translations }, fetched);
        Assert.Empty(fetched.Translations);
    }

    [Fact]
    public async Task Add_song_leaves_missing_optional_fields_empty()
    {
        var tools = await ToolsAsync();
        var added = await tools.AddSong("Title", "Line", cancellationToken: Ct);
        Assert.Equal((string.Empty, string.Empty, string.Empty), (added.Author, added.Ccli, added.Copyright));
    }

    [Theory]
    [InlineData("", "Lyrics")]
    [InlineData("Title", "  ")]
    public async Task Add_song_needs_a_title_and_lyrics(string title, string lyrics)
    {
        var tools = await ToolsAsync();
        var error = await Assert.ThrowsAsync<McpException>(() => tools.AddSong(title, lyrics, cancellationToken: Ct));
        Assert.Equal("title and lyrics are required.", error.Message);
        Assert.Empty(await tools.SearchSongs("Title", cancellationToken: Ct));
    }

    [Fact]
    public async Task Song_statistics_report_the_usage_of_a_period()
    {
        var tools = await ToolsAsync();
        static string Iso(DateTime day) => day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var today = DateTime.Today;
        var noon = new DateTimeOffset(today.AddHours(12));
        Assert.Empty((await tools.GetSongStatistics(cancellationToken: Ct)).Songs);

        var night = new Song { Title = "Silent Night", Author = "Mohr", Ccli = "27333", Copyright = "Public domain", Lyrics = "Silent night" };
        var grace = new Song { Title = "Amazing Grace", Author = "Newton", Lyrics = "Amazing grace" };
        await _songs!.SaveAsync(night, Ct);
        await _songs.SaveAsync(grace, Ct);
        Assert.True(await _songs.RecordUseAsync(night, noon.AddDays(-10), Ct));
        Assert.True(await _songs.RecordUseAsync(night, noon.AddDays(-3), Ct));
        Assert.True(await _songs.RecordUseAsync(grace, noon.AddDays(-3), Ct));
        Assert.True(await _songs.RecordUseAsync(grace, noon.AddDays(-300), Ct));

        // Without dates: the last six months, as the song usage report starts with. Most used first.
        var recent = await tools.GetSongStatistics(cancellationToken: Ct);
        Assert.Equal((Iso(today.AddMonths(-6)), Iso(today), 3), (recent.From, recent.To, recent.TotalUses));
        Assert.Equal(["Silent Night", "Amazing Grace"], recent.Songs.Select(s => s.Title));
        Assert.Equal(new SongStatistic("Silent Night", "Mohr", "27333", "Public domain", 2, Iso(today.AddDays(-10)), Iso(today.AddDays(-3))), recent.Songs[0]);

        // Both days of the period count.
        var day = await tools.GetSongStatistics(Iso(today.AddDays(-300)), Iso(today.AddDays(-300)), Ct);
        Assert.Equal(("Amazing Grace", 1), (Assert.Single(day.Songs).Title, day.TotalUses));
        Assert.Equal(4, (await tools.GetSongStatistics(Iso(today.AddDays(-300)), cancellationToken: Ct)).TotalUses);
        Assert.Equal(1, (await tools.GetSongStatistics(to: Iso(today.AddDays(-5)), cancellationToken: Ct)).TotalUses);

        Assert.Equal("to must not be before from.", (await Assert.ThrowsAsync<McpException>(() => tools.GetSongStatistics(Iso(today), Iso(today.AddDays(-1)), Ct))).Message);
        Assert.Equal("from 'last year' is not a date as yyyy-MM-dd.", (await Assert.ThrowsAsync<McpException>(() => tools.GetSongStatistics("last year", cancellationToken: Ct))).Message);
        await Assert.ThrowsAsync<McpException>(() => tools.GetSongStatistics(to: "9999-12-31", cancellationToken: Ct));
    }

    [Fact]
    public async Task Get_song_reports_an_unknown_id()
    {
        var tools = await ToolsAsync();
        var error = await Assert.ThrowsAsync<McpException>(() => tools.GetSong(404, Ct));
        Assert.Equal("There is no song with id 404.", error.Message);
    }

    [Fact]
    public async Task Get_song_lists_the_translations()
    {
        var tools = await ToolsAsync();
        var song = new Song { Title = "Amazing Grace", Lyrics = "Amazing grace", Key = "G", Sequence = "V1 V1" };
        song.Translations["Deutsch"] = "Erstaunliche Gnade";
        var id = await _songs!.SaveAsync(song, Ct);

        var details = await tools.GetSong(id, Ct);

        Assert.Equal(["Deutsch"], details.Translations);
        Assert.Equal("G", details.Key);
        Assert.Equal("V1 V1", details.Sequence);
    }

    [Fact]
    public async Task Search_songs_keeps_the_limit_between_1_and_100()
    {
        var tools = await ToolsAsync();
        await tools.AddSong("Grace One", "grace", cancellationToken: Ct);
        await tools.AddSong("Grace Two", "grace", cancellationToken: Ct);

        Assert.Single(await tools.SearchSongs("grace", 0, Ct));
        var all = await tools.SearchSongs("grace", 1000, Ct);
        Assert.Equal(["Grace One", "Grace Two"], all.Select(s => s.Title).Order(StringComparer.Ordinal));
        Assert.Empty(await tools.SearchSongs(null!, cancellationToken: Ct));
    }

    // ---- Bibles and themes ----

    [Fact]
    public async Task List_bibles_is_empty_without_bibles()
    {
        var tools = await ToolsAsync();
        Assert.Empty(await tools.ListBibles(Ct));
    }

    [Fact]
    public async Task List_bibles_marks_the_default_bible_from_the_options()
    {
        var tools = await ToolsAsync();
        await LoadBiblesAsync();

        Assert.Equal([new BibleInfo("King James", true, 1), new BibleInfo("Statenvertaling", false, 1)], await tools.ListBibles(Ct));

        _settings.DefaultBible = "Statenvertaling";
        Assert.Equal([new BibleInfo("King James", false, 1), new BibleInfo("Statenvertaling", true, 1)], await tools.ListBibles(Ct));
    }

    [Fact]
    public async Task Get_bible_passage_returns_the_verses()
    {
        var tools = await ToolsAsync();
        await LoadBiblesAsync();

        var passage = await tools.GetBiblePassage("John 3:16-17", cancellationToken: Ct);

        Assert.Equal("King James", passage.Bible);
        Assert.Equal([new PassageVerseText(3, 16, "For God so loved the world"), new PassageVerseText(3, 17, "For God sent not his Son")], passage.Verses);
        Assert.Contains("3:16", passage.Reference, StringComparison.Ordinal);

        var dutch = await tools.GetBiblePassage("Johannes 3:16", "statenvertaling", Ct);
        Assert.Equal("Want alzo lief heeft God de wereld gehad", Assert.Single(dutch.Verses).Text);
    }

    [Theory]
    [InlineData("not a reference", null, "'not a reference' is not a Bible reference such as 'John 3:16-18'.")]
    [InlineData("John 4:1", null, "'John 4:1' was not found in King James.")]
    [InlineData("John 3:16", "Vulgata", "There is no Bible 'Vulgata'. Bibles: King James, Statenvertaling.")]
    public async Task Get_bible_passage_explains_what_is_wrong(string reference, string? bible, string expected)
    {
        var tools = await ToolsAsync();
        await LoadBiblesAsync();
        var error = await Assert.ThrowsAsync<McpException>(() => tools.GetBiblePassage(reference, bible, Ct));
        Assert.Equal(expected, error.Message);
    }

    [Fact]
    public async Task Get_bible_passage_without_bibles_says_none_are_installed()
    {
        var tools = await ToolsAsync();
        var error = await Assert.ThrowsAsync<McpException>(() => tools.GetBiblePassage("John 3:16", cancellationToken: Ct));
        Assert.Equal("No Bibles are installed in Cantibeam.", error.Message);
    }

    [Fact]
    public async Task List_themes_returns_the_saved_theme_names()
    {
        var tools = await ToolsAsync();
        Assert.Empty(await tools.ListThemes(Ct));
        await _songs!.SaveThemeAsync(Theme.Default with { Name = "Evening" }, Ct);
        await _songs.SaveThemeAsync(Theme.Default with { Name = "advent" }, Ct);
        Assert.Equal(["advent", "Evening"], await tools.ListThemes(Ct));
    }

    // ---- Word documents ----

    [Fact]
    public async Task Read_word_document_reads_a_docx_from_disk()
    {
        var tools = await ToolsAsync();
        var path = Path.Combine(_dir, "order.docx");
        WriteDocx(path, """<w:p><w:r><w:t>Welcome</w:t></w:r></w:p>""");
        Assert.Equal("Welcome", await tools.ReadWordDocument(path, Ct));
    }

    [Fact]
    public async Task Read_word_document_refuses_paths_it_cannot_read()
    {
        var tools = await ToolsAsync();
        var missing = Path.Combine(_dir, "missing.docx");
        var broken = Path.Combine(_dir, "broken.docx");
        await File.WriteAllTextAsync(broken, "this is not a zip file", Ct);

        Assert.Equal("path must be the full path of a .docx file.", (await Assert.ThrowsAsync<McpException>(() => tools.ReadWordDocument("order.docx", Ct))).Message);
        Assert.Equal("path must be the full path of a .docx file.", (await Assert.ThrowsAsync<McpException>(() => tools.ReadWordDocument(" ", Ct))).Message);
        Assert.Equal("Only Word documents (.docx) can be read. Save older .doc files as .docx first.", (await Assert.ThrowsAsync<McpException>(() => tools.ReadWordDocument(Path.Combine(_dir, "old.doc"), Ct))).Message);
        Assert.Equal($"The file '{missing}' does not exist.", (await Assert.ThrowsAsync<McpException>(() => tools.ReadWordDocument(missing, Ct))).Message);
        Assert.StartsWith("The document could not be read: ", (await Assert.ThrowsAsync<McpException>(() => tools.ReadWordDocument(broken, Ct))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Word_documents_keep_content_controls_line_breaks_and_titles()
    {
        const string body = """
            <w:p><w:pPr><w:pStyle w:val="Title"/></w:pPr><w:r><w:t>Sunday service</w:t></w:r></w:p>
            <w:p><w:pPr><w:pStyle w:val="Heading2"/></w:pPr><w:r><w:t>Songs</w:t></w:r></w:p>
            <w:p><w:pPr><w:pStyle w:val="Unknown"/></w:pPr><w:r><w:t>One</w:t><w:br/><w:t>Two</w:t><w:cr/><w:t>Three</w:t></w:r></w:p>
            <w:p/>
            <w:sdt><w:sdtPr/><w:sdtContent><w:p><w:r><w:t>Inside a control</w:t></w:r></w:p></w:sdtContent></w:sdt>
            <w:sdt><w:sdtPr/></w:sdt>
            <w:bookmarkStart/>
            """;
        const string styles = """
            <w:styles xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
              <w:style w:styleId="Title"><w:name w:val="Title"/></w:style>
              <w:style w:styleId="Heading2"><w:name w:val="heading 2"/></w:style>
              <w:style w:styleId="Heading9"><w:name w:val="heading 9"/></w:style>
              <w:style w:styleId="NoName"/>
              <w:style><w:name w:val="heading 1"/></w:style>
            </w:styles>
            """;
        using var docx = Docx(body, styles);

        var text = await WordDocumentReader.ReadAsync(docx, Ct);

        Assert.Equal("# Sunday service\n## Songs\nOne\nTwo\nThree\n\nInside a control", text.ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task Word_documents_without_styles_or_body_still_read()
    {
        using var noStyles = Docx("""<w:p><w:pPr><w:pStyle w:val="Heading1"/></w:pPr><w:r><w:t>Plain</w:t></w:r></w:p>""", styles: null);
        Assert.Equal("Plain", await WordDocumentReader.ReadAsync(noStyles, Ct));

        using var empty = new MemoryStream();
        using (var archive = new ZipArchive(empty, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(archive, "word/document.xml", """<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"/>""");
        }

        empty.Position = 0;
        Assert.Equal(string.Empty, await WordDocumentReader.ReadAsync(empty, Ct));
    }

    [Fact]
    public async Task Very_long_word_documents_are_cut_off_with_a_note()
    {
        var line = new string('x', 1000);
        var body = string.Concat(Enumerable.Repeat($"<w:p><w:r><w:t>{line}</w:t></w:r></w:p>", 250));
        using var docx = Docx(body, styles: null);

        var text = await WordDocumentReader.ReadAsync(docx, Ct);

        Assert.EndsWith("\n\n[The document is longer; the rest was left out.]", text, StringComparison.Ordinal);
        Assert.Equal(WordDocumentReader.MaxCharacters + "\n\n[The document is longer; the rest was left out.]".Length, text.Length);
    }

    // ---- Schedules ----

    [Fact]
    public async Task Create_schedule_saves_in_the_schedules_folder_and_reports_the_items()
    {
        var tools = await ToolsAsync();
        Directory.CreateDirectory(Library().Paths.SchedulesDirectory);
        var song = await tools.AddSong("Amazing Grace", "Verse 1\nAmazing grace\n\nVerse 2\nHow sweet", cancellationToken: Ct);
        ScheduleItemSpec[] items =
        [
            new() { Type = "text", Text = "Welcome\n\nPlease be seated" },
            new() { Type = "song", SongId = song.Id },
            new() { Type = "overview" },
        ];

        var result = await tools.CreateSchedule("Service 13 December", items, cancellationToken: Ct);

        var expectedPath = Path.Combine(_dir, "schedules", "Service 13 December.cbschedule");
        Assert.Equal(expectedPath, result.Path);
        Assert.True(File.Exists(expectedPath));
        Assert.Equal([new ScheduleItemResult(1, "Text", "Welcome", 2), new ScheduleItemResult(2, "Song", "Amazing Grace", 2), new ScheduleItemResult(3, "Overview", "Order of service", 1)], result.Items);

        var again = await Assert.ThrowsAsync<McpException>(() => tools.CreateSchedule("Service 13 December", items, cancellationToken: Ct));
        Assert.Equal($"'{expectedPath}' already exists. Choose another name or set overwrite.", again.Message);

        var replaced = await tools.CreateSchedule("Service 13 December", [items[0]], overwrite: true, cancellationToken: Ct);
        Assert.Single(replaced.Items);
        var loaded = await ScheduleFile.LoadAsync(expectedPath, Path.Combine(_dir, "media"), Ct);
        Assert.Equal(["Welcome"], loaded.Items.Select(i => i.Title));
    }

    [Fact]
    public async Task Create_schedule_saves_in_a_given_folder()
    {
        var tools = await ToolsAsync();
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "elsewhere")).FullName;
        var result = await tools.CreateSchedule("Evening", [new ScheduleItemSpec { Type = "countdown", Minutes = 5 }], $"  {folder}  ", cancellationToken: Ct);
        Assert.Equal(Path.Combine(folder, "Evening.cbschedule"), result.Path);
        Assert.Equal("Countdown", Assert.Single(result.Items).Kind);
    }

    [Fact]
    public async Task Create_schedule_refuses_bad_folders_and_names()
    {
        var tools = await ToolsAsync();
        var missing = Path.Combine(_dir, "nope");
        ScheduleItemSpec[] items = [new() { Type = "text", Text = "Hi" }];

        Assert.Equal("Folder must be a full path.", (await Assert.ThrowsAsync<McpException>(() => tools.CreateSchedule("A", items, "relative", cancellationToken: Ct))).Message);
        Assert.Equal($"The folder '{missing}' does not exist.", (await Assert.ThrowsAsync<McpException>(() => tools.CreateSchedule("A", items, missing, cancellationToken: Ct))).Message);
        Assert.Equal("Name must contain letters or digits.", (await Assert.ThrowsAsync<McpException>(() => tools.CreateSchedule(null!, items, _dir, cancellationToken: Ct))).Message);
    }

    [Fact]
    public async Task Create_schedule_saves_nothing_when_an_item_is_wrong()
    {
        var tools = await ToolsAsync();

        var error = await Assert.ThrowsAsync<McpException>(() => tools.CreateSchedule("Broken", [new ScheduleItemSpec { Type = "text" }], _dir, cancellationToken: Ct));
        Assert.Equal("Nothing was saved. Fix these items:\nItem 1 (text): text is required.", error.Message);

        var empty = await Assert.ThrowsAsync<McpException>(() => tools.CreateSchedule("Broken", null!, _dir, cancellationToken: Ct));
        Assert.Equal("Nothing was saved. Fix these items:\nThe schedule has no items.", empty.Message);
        Assert.False(File.Exists(Path.Combine(_dir, "Broken.cbschedule")));
    }

    [Fact]
    public async Task Schedule_items_of_every_media_kind_need_existing_files()
    {
        var tools = await ToolsAsync();
        var picture = Path.Combine(_dir, "pictures", "one.png");
        Directory.CreateDirectory(Path.GetDirectoryName(picture)!);
        await File.WriteAllBytesAsync(picture, [1], Ct);
        var second = Path.Combine(_dir, "pictures", "two.png");
        await File.WriteAllBytesAsync(second, [2], Ct);

        ScheduleItemSpec[] specs =
        [
            new() { Type = "image", Path = picture },
            new() { Type = "images", Paths = [picture, second] },
            new() { Type = "images", Title = " Holiday ", Paths = [second] },
            new() { Type = " VIDEO ", Path = picture },
            new() { Type = "audio", Path = picture },
            new() { Type = "presentation", Path = picture },
        ];
        var (schedule, errors) = await ScheduleBuilder.BuildAsync(specs, _songs!, () => Task.FromResult(_bibles), [], _settings, Ct);

        Assert.Empty(errors);
        Assert.Equal(
            [ScheduleItemKind.Image, ScheduleItemKind.ImageGroup, ScheduleItemKind.ImageGroup, ScheduleItemKind.Video, ScheduleItemKind.Audio, ScheduleItemKind.Presentation],
            schedule.Items.Select(i => i.Kind));
        Assert.Equal(["one.png", "pictures", "Holiday", "one.png", "one.png", "one.png"], schedule.Items.Select(i => i.Title));
        Assert.Equal([picture, second], ((ImageGroupItem)schedule.Items[1]).Paths);
    }

    [Fact]
    public async Task Schedule_items_report_missing_or_wrong_fields()
    {
        await ToolsAsync();
        var song = new Song { Title = "Plain", Lyrics = "x" };
        var plainId = await _songs!.SaveAsync(song, Ct);
        var translated = new Song { Title = "Translated", Lyrics = "x" };
        translated.Translations["Deutsch"] = "y";
        var translatedId = await _songs.SaveAsync(translated, Ct);

        ScheduleItemSpec[] specs =
        [
            new() { Type = "song" },
            new() { Type = "song", SongId = plainId, Translation = "Deutsch" },
            new() { Type = "song", SongId = translatedId, Translation = "Français" },
            new() { Type = "countdown", Until = "25:99" },
            new() { Type = "countdown", Minutes = 0 },
            new() { Type = "image", Path = Path.Combine(_dir, "none.png") },
            new() { Type = "images", Paths = [] },
            new() { Type = "images" },
            new() { Type = "bible", Reference = "John 3:16" },
            new() { Type = "song", SongId = plainId, Verses = "all of them" },
        ];
        var (schedule, errors) = await ScheduleBuilder.BuildAsync(specs, _songs, () => Task.FromResult(_bibles), [], _settings, Ct);

        Assert.Empty(schedule.Items);
        Assert.Equal(
            [
                "Item 1 (song): songId is required.",
                "Item 2 (song): 'Plain' has no translation 'Deutsch'. It has no translations.",
                "Item 3 (song): 'Translated' has no translation 'Français'. Translations: Deutsch.",
                "Item 4 (countdown): until '25:99' is not a time such as 10:00.",
                "Item 5 (countdown): give minutes (more than 0) or until.",
                $"Item 6 (image): the file '{Path.Combine(_dir, "none.png")}' does not exist.",
                "Item 7 (images): paths is required.",
                "Item 8 (images): paths is required.",
                "Item 9 (bible): no Bibles are installed in Cantibeam.",
                "Item 10 (song): verses 'all of them' are not numbers such as '1, 3, 5' or '1-3'.",
            ],
            errors);

        var (verses, none) = await ScheduleBuilder.BuildAsync([new() { Type = "song", SongId = plainId, Verses = "1 en 2" }], _songs, () => Task.FromResult(_bibles), [], _settings, Ct);
        Assert.Empty(none);
        Assert.Equal("1, 2", ((SongItem)Assert.Single(verses.Items)).Verses);
    }

    [Fact]
    public async Task Countdowns_and_texts_get_sensible_titles()
    {
        await ToolsAsync();
        var longLine = new string('a', 30) + " " + new string('b', 30);
        ScheduleItemSpec[] specs =
        [
            new() { Type = "countdown", Until = "9:30", Title = " Start ", Text = " Starting at {time} " },
            new() { Type = "countdown", Minutes = 10_000 },
            new() { Type = "announcement", Text = longLine + "\nsecond line" },
            new() { Type = "passage", Reference = "John 3:16" },
        ];
        await LoadBiblesAsync();
        _settings.DefaultBible = "Statenvertaling";
        var (schedule, errors) = await ScheduleBuilder.BuildAsync(specs, _songs!, () => Task.FromResult(_bibles), [], _settings, Ct);

        Assert.Empty(errors);
        var start = (CountdownItem)schedule.Items[0];
        Assert.Equal("Start", start.Title);
        Assert.Equal(new TimeOnly(9, 30), start.Spec.Until);
        Assert.Null(start.Spec.Duration);
        Assert.Equal("Starting at {time}", start.Spec.Text);

        var capped = (CountdownItem)schedule.Items[1];
        Assert.Equal("Countdown", capped.Title);
        Assert.Equal(TimeSpan.FromHours(24), capped.Spec.Duration);
        Assert.Equal(new CountdownSpec().Text, capped.Spec.Text);

        Assert.Equal(new string('a', 30) + " " + new string('b', 9) + "...", schedule.Items[2].Title);
        Assert.Equal("Statenvertaling", ((BiblePassageItem)schedule.Items[3]).BibleName);
    }

    [Fact]
    public void Long_schedule_names_are_shortened()
    {
        var name = new string('n', 150);
        Assert.Equal(new string('n', 100) + ".cbschedule", ScheduleBuilder.FileNameFor(name));
        Assert.Equal("Service.cbschedule", ScheduleBuilder.FileNameFor("Service .cbschedule"));
    }

    // ---- Assistant inside the program ----

    [Fact]
    public async Task The_assistant_needs_an_order_of_service()
    {
        await ToolsAsync();
        var config = new AiConfig(AiProvider.Custom, null, "test", new Uri("http://127.0.0.1:1/v1"));
        var error = await Assert.ThrowsAsync<AiException>(() => ScheduleAssistant.BuildAsync(config, Library(), "  ", "English", cancellationToken: Ct));
        Assert.Equal("The order of service is empty.", error.Message);
    }

    [Fact]
    public async Task The_assistant_reports_each_step_and_passes_tool_results_back()
    {
        await ToolsAsync();
        await LoadBiblesAsync();
        var id = await _songs!.SaveAsync(new Song { Title = "Amazing Grace", Lyrics = "Amazing grace" }, Ct);
        using var server = new FakeAiServer(
            FakeAiServer.OpenAiToolCall("c1", "get_song", new { id }),
            FakeAiServer.OpenAiToolCall("c2", "get_bible_passage", new { reference = "John 3:16" }),
            FakeAiServer.OpenAiToolCall("c3", "list_bibles", new { }),
            FakeAiServer.OpenAiToolCall("c4", "list_themes", new { }),
            FakeAiServer.OpenAiToolCall("c5", "get_song", new { id = 999 }),
            FakeAiServer.OpenAiText("  Nothing to add.  "));
        var steps = new List<AssistantStep>();
        var config = new AiConfig(AiProvider.Custom, null, "test", server.OpenAiBase);

        var result = await ScheduleAssistant.BuildAsync(config, Library(), "Reading: John 3:16", "Nederlands", new ListProgress(steps), Ct);

        Assert.Null(result.Schedule);
        Assert.Equal("Nothing to add.", result.Report);
        Assert.Equal(
            [new AssistantStep("get_song", id.ToString(System.Globalization.CultureInfo.InvariantCulture)), new AssistantStep("get_bible_passage", "John 3:16"), new AssistantStep("list_bibles", ""), new AssistantStep("list_themes", ""), new AssistantStep("get_song", "999")],
            steps);

        string ToolResult(int request, int message)
        {
            using var body = System.Text.Json.JsonDocument.Parse(server.Requests[request].Body);
            return body.RootElement.GetProperty("messages")[message].GetProperty("content").GetString()!;
        }

        using (var song = System.Text.Json.JsonDocument.Parse(ToolResult(1, 3)))
        {
            Assert.Equal("Amazing Grace", song.RootElement.GetProperty("title").GetString());
        }

        Assert.Contains("For God so loved the world", ToolResult(2, 5), StringComparison.Ordinal);
        Assert.Contains("King James", ToolResult(3, 7), StringComparison.Ordinal);
        Assert.Equal("[]", ToolResult(4, 9));
        Assert.Equal("Error: There is no song with id 999.", ToolResult(5, 11));
    }

    // ---- Server ----

    [Fact]
    public async Task The_server_reports_a_port_in_use_and_stays_stopped()
    {
        await ToolsAsync();
        using var taken = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        taken.Start();
        var port = ((System.Net.IPEndPoint)taken.LocalEndpoint).Port;
        await using var host = new McpServerHost();

        await Assert.ThrowsAnyAsync<IOException>(() => host.StartAsync(port, "0123456789abcdef0123", Library()));

        Assert.False(host.IsRunning);
    }

    [Fact]
    public async Task The_server_restarts_on_another_port_and_stops()
    {
        await ToolsAsync();
        await using var host = new McpServerHost();
        var first = FreePort();
        await host.StartAsync(first, "0123456789abcdef0123", Library());
        Assert.True(host.IsRunning);
        Assert.Equal(first, host.Port);

        var second = FreePort();
        await host.StartAsync(second, "0123456789abcdef0123", Library());
        Assert.Equal(second, host.Port);

        await host.StopAsync();
        Assert.False(host.IsRunning);
        await host.StopAsync();
    }

    private static int FreePort()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
    }

    private sealed class ListProgress(List<AssistantStep> steps) : IProgress<AssistantStep>
    {
        public void Report(AssistantStep value) => steps.Add(value);
    }

    private static MemoryStream Docx(string body, string? styles)
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(archive, "word/document.xml", $"""<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>{body}</w:body></w:document>""");
            if (styles is not null)
            {
                Write(archive, "word/styles.xml", styles);
            }
        }

        stream.Position = 0;
        return stream;
    }

    private static void WriteDocx(string path, string body)
    {
        using var docx = Docx(body, styles: null);
        File.WriteAllBytes(path, docx.ToArray());
    }

    private static void Write(ZipArchive archive, string name, string text)
    {
        using var writer = new StreamWriter(archive.CreateEntry(name).Open(), new UTF8Encoding(false));
        writer.Write(text);
    }
}
