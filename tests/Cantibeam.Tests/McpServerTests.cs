using System.IO.Compression;
using System.Text;
using Cantibeam.Core.Bible;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Settings;
using Cantibeam.Core.Songs;
using Cantibeam.Core.Storage;
using Cantibeam.Core.Themes;
using Cantibeam.Mcp;

namespace Cantibeam.Tests;

public sealed class McpServerTests : IDisposable
{
    private const string GoodToken = "0123456789abcdef0123";
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-mcp-").FullName;

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public async Task Server_needs_the_token_and_lists_the_tools()
    {
        var ct = TestContext.Current.CancellationToken;
        using var songs = new SongRepository(Path.Combine(_dir, "db.sqlite"));
        await songs.InitialiseAsync(ct);
        await songs.SaveAsync(new Song { Title = "Amazing Grace", Lyrics = "Amazing grace" }, ct);
        var library = new CantibeamLibrary(new AppPaths(_dir), songs, () => Task.FromResult(new BibleLibrary()), () => new AppSettings());
        var port = FreePort();
        await using var host = new McpServerHost();
        await Assert.ThrowsAsync<ArgumentException>(() => host.StartAsync(port, "too-short", library));
        await host.StartAsync(port, GoodToken, library);

        using var http = new HttpClient();
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, (await PostAsync(http, port, null, "tools/list", "{}", ct)).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, (await PostAsync(http, port, "wrong-token-0000000000", "tools/list", "{}", ct)).StatusCode);

        var tools = await PostAsync(http, port, GoodToken, "tools/list", "{}", ct);
        var text = await tools.Content.ReadAsStringAsync(ct);
        Assert.True(tools.IsSuccessStatusCode, text);
        foreach (var name in new[] { "read_word_document", "search_songs", "get_song", "add_song", "get_song_statistics", "list_bibles", "get_bible_passage", "list_themes", "create_schedule" })
        {
            Assert.Contains($"\"name\":\"{name}\"", text, StringComparison.Ordinal);
        }

        var search = await PostAsync(http, port, GoodToken, "tools/call", """{"name":"search_songs","arguments":{"query":"grace"}}""", ct);
        Assert.Contains("Amazing Grace", await search.Content.ReadAsStringAsync(ct), StringComparison.Ordinal);

        var statistics = await PostAsync(http, port, GoodToken, "tools/call", """{"name":"get_song_statistics","arguments":{"from":"2026-01-01","to":"2026-06-30"}}""", ct);
        Assert.Contains("totalUses", await statistics.Content.ReadAsStringAsync(ct), StringComparison.Ordinal);
    }

    [Fact]
    public void Setup_texts_carry_the_address_and_token()
    {
        Assert.Equal("http://localhost:1112/mcp", McpServerHost.Endpoint(1112));
        Assert.Equal($"claude mcp add --scope user --transport http cantibeam http://localhost:1112/mcp --header \"Authorization: Bearer {GoodToken}\"", McpServerHost.ClaudeCodeCommand(1112, GoodToken));
        using var openCode = System.Text.Json.JsonDocument.Parse(McpServerHost.OpenCodeConfig(1112, GoodToken));
        var server = openCode.RootElement.GetProperty("mcp").GetProperty("servers").GetProperty("cantibeam");
        Assert.Equal("remote", server.GetProperty("type").GetString());
        Assert.Equal("http://localhost:1112/mcp", server.GetProperty("url").GetString());
        Assert.False(server.GetProperty("oauth").GetBoolean());
        Assert.Equal($"Bearer {GoodToken}", server.GetProperty("headers").GetProperty("Authorization").GetString());

        var codex = McpServerHost.CodexConfig(1112, GoodToken).ReplaceLineEndings("|");
        Assert.Equal($"[mcp_servers.cantibeam]|url = \"http://localhost:1112/mcp\"|http_headers = {{ \"Authorization\" = \"Bearer {GoodToken}\" }}", codex);
    }

    private static int FreePort()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient http, int port, string? token, string method, string parameters, CancellationToken ct)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, McpServerHost.Endpoint(port))
        {
            Content = new StringContent($$"""{"jsonrpc":"2.0","id":1,"method":"{{method}}","params":{{parameters}}}""", Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        request.Headers.Add("MCP-Protocol-Version", "2025-06-18");
        if (token is not null)
        {
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        }

        return http.SendAsync(request, ct);
    }

    [Fact]
    public void Bearer_token_must_match_exactly()
    {
        var token = new BearerToken(GoodToken);
        Assert.True(token.Accepts("Bearer " + GoodToken));
        Assert.True(token.Accepts("bearer " + GoodToken));
        Assert.False(token.Accepts(null));
        Assert.False(token.Accepts(GoodToken));
        Assert.False(token.Accepts("Bearer " + GoodToken + "0"));
        Assert.False(token.Accepts("Basic " + GoodToken));
        Assert.NotEqual(BearerToken.Generate(), BearerToken.Generate());
        Assert.True(BearerToken.Generate().Length >= BearerToken.MinimumLength);
    }

    [Fact]
    public async Task Reads_word_documents_as_simple_markdown()
    {
        const string body = """
            <w:p><w:pPr><w:pStyle w:val="Kop1"/><w:tabs><w:tab w:val="left" w:pos="720"/></w:tabs></w:pPr><w:r><w:t>Order of service</w:t></w:r></w:p>
            <w:p><w:r><w:t xml:space="preserve">Welcome </w:t></w:r><w:r><w:t>and prayer</w:t></w:r></w:p>
            <w:p><w:pPr><w:numPr><w:ilvl w:val="0"/><w:numId w:val="1"/></w:numPr></w:pPr><w:r><w:t>Song:</w:t><w:tab/><w:t>Amazing Grace</w:t></w:r></w:p>
            <w:tbl><w:tr><w:tc><w:p><w:r><w:t>Reading</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>John 3:16-17</w:t></w:r></w:p></w:tc></w:tr></w:tbl>
            """;
        const string styles = """<w:styles xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:style w:styleId="Kop1"><w:name w:val="heading 1"/></w:style></w:styles>""";
        using var docx = Docx(body, styles);

        var text = await WordDocumentReader.ReadAsync(docx, TestContext.Current.CancellationToken);

        Assert.Equal("# Order of service\nWelcome and prayer\n- Song:\tAmazing Grace\n| Reading | John 3:16-17 |", text.Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Refuses_files_that_are_not_word_documents()
    {
        using var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
        {
            archive.CreateEntry("hello.txt");
        }

        zip.Position = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() => WordDocumentReader.ReadAsync(zip, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Builds_and_saves_a_schedule_from_item_descriptions()
    {
        var ct = TestContext.Current.CancellationToken;
        using var songs = new SongRepository(Path.Combine(_dir, "db.sqlite"));
        await songs.InitialiseAsync(ct);
        var song = new Song { Title = "Amazing Grace", Lyrics = "Verse 1\nAmazing grace\n\nVerse 2\nT'was grace" };
        song.Translations["Nederlands"] = "Vers 1\nGenade";
        var songId = await songs.SaveAsync(song, ct);
        var bibles = await BiblesAsync();
        IReadOnlyList<Theme> themes = [Theme.Default];

        ScheduleItemSpec[] specs =
        [
            new() { Type = "countdown", Minutes = 5 },
            new() { Type = "text", Text = "Welcome\nto our service" },
            new() { Type = "song", SongId = songId, Translation = "nederlands", Theme = Theme.Default.Name.ToUpperInvariant() },
            new() { Type = "bible", Reference = "John 3:16-17" },
        ];
        var (schedule, errors) = await ScheduleBuilder.BuildAsync(specs, songs, () => Task.FromResult(bibles), themes, new AppSettings(), ct);

        Assert.Empty(errors);
        Assert.Equal([ScheduleItemKind.Countdown, ScheduleItemKind.Text, ScheduleItemKind.Song, ScheduleItemKind.BiblePassage], schedule.Items.Select(i => i.Kind));
        Assert.Equal("Welcome", schedule.Items[1].Title);
        Assert.Equal("Nederlands", ((SongItem)schedule.Items[2]).Translation);
        Assert.Equal(Theme.Default.Name, schedule.Items[2].ThemeName);
        Assert.Equal(2, ((BiblePassageItem)schedule.Items[3]).Verses.Count);

        var path = Path.Combine(_dir, ScheduleBuilder.FileNameFor("Service 13 December"));
        await ScheduleFile.SaveAsync(schedule, path, embedMedia: false, ct);
        var loaded = await ScheduleFile.LoadAsync(path, Path.Combine(_dir, "media"), ct);
        Assert.Equal(schedule.Items.Select(i => i.Title), loaded.Items.Select(i => i.Title));
    }

    [Fact]
    public async Task Reports_every_wrong_item_at_once()
    {
        var ct = TestContext.Current.CancellationToken;
        using var songs = new SongRepository(Path.Combine(_dir, "db.sqlite"));
        await songs.InitialiseAsync(ct);
        var bibles = await BiblesAsync();

        ScheduleItemSpec[] specs =
        [
            new() { Type = "song", SongId = 999 },
            new() { Type = "bible", Reference = "not a reference" },
            new() { Type = "bible", Reference = "John 3:16", Bible = "Missing Version" },
            new() { Type = "text", Text = "Fine", Theme = "No such theme" },
            new() { Type = "countdown" },
            new() { Type = "video", Path = "relative.mp4" },
            new() { Type = "dance" },
        ];
        var (_, errors) = await ScheduleBuilder.BuildAsync(specs, songs, () => Task.FromResult(bibles), [Theme.Default], new AppSettings(), ct);

        Assert.Equal(specs.Length, errors.Count);
        Assert.StartsWith("Item 1 (song): there is no song with id 999", errors[0], StringComparison.Ordinal);
        Assert.Contains("Bibles: Test Version", errors[2], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Service 13 December", "Service 13 December.cbschedule")]
    [InlineData("..\\..\\Windows\\evil", "....Windowsevil.cbschedule")]
    [InlineData("a/b:c*d?.cbschedule", "abcd.cbschedule")]
    public void Schedule_names_cannot_leave_the_folder(string name, string expected) =>
        Assert.Equal(expected, ScheduleBuilder.FileNameFor(name));

    [Fact]
    public void Schedule_name_needs_letters() =>
        Assert.Throws<ArgumentException>(() => ScheduleBuilder.FileNameFor(" ?* "));

    private async Task<BibleLibrary> BiblesAsync()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "bibles")).FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "test.xml"), """
            <?xml version="1.0" encoding="utf-8"?>
            <XMLBIBLE biblename="Test Version">
              <BIBLEBOOK bnumber="43" bname="John">
                <CHAPTER cnumber="3"><VERS vnumber="16">For God so loved the world</VERS><VERS vnumber="17">For God sent not his Son</VERS></CHAPTER>
              </BIBLEBOOK>
            </XMLBIBLE>
            """, TestContext.Current.CancellationToken);
        var library = new BibleLibrary();
        Assert.Empty(await library.LoadDirectoryAsync(folder, TestContext.Current.CancellationToken));
        return library;
    }

    private static MemoryStream Docx(string body, string styles)
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(archive, "word/document.xml", $"""<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>{body}</w:body></w:document>""");
            Write(archive, "word/styles.xml", styles);
        }

        stream.Position = 0;
        return stream;
    }

    private static void Write(ZipArchive archive, string name, string text)
    {
        using var writer = new StreamWriter(archive.CreateEntry(name).Open(), new UTF8Encoding(false));
        writer.Write(text);
    }
}
