using System.Net;
using System.Text.Json;
using System.Text;
using Cantibeam.Ai;
using Cantibeam.Core.Bible;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Settings;
using Cantibeam.Core.Songs;
using Cantibeam.Core.Storage;
using Cantibeam.Mcp;

namespace Cantibeam.Tests;

/// <summary>A stand-in AI server: answers each request with the next scripted reply and keeps the requests.</summary>
internal sealed class FakeAiServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly Task _loop;

    public FakeAiServer(params string[] replies)
    {
        Port = FreePort();
        _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
        _listener.Start();
        _loop = Task.Run(async () =>
        {
            foreach (var reply in replies)
            {
                var context = await _listener.GetContextAsync();
                using (var reader = new StreamReader(context.Request.InputStream))
                {
                    Requests.Add((context.Request.Url!.AbsolutePath, await reader.ReadToEndAsync()));
                }

                var bytes = Encoding.UTF8.GetBytes(reply);
                context.Response.ContentType = "application/json";
                await context.Response.OutputStream.WriteAsync(bytes);
                context.Response.Close();
            }
        });
    }

    public int Port { get; }

    public List<(string Path, string Body)> Requests { get; } = [];

    public Uri OpenAiBase => new($"http://127.0.0.1:{Port}/v1");

    public Uri ClaudeBase => new($"http://127.0.0.1:{Port}");

    public Task Done => _loop;

    public void Dispose() => _listener.Close();

    /// <summary>An OpenAI chat completion with text.</summary>
    public static string OpenAiText(string text) =>
        JsonSerializer.Serialize(new { choices = new[] { new { finish_reason = "stop", message = new { role = "assistant", content = text } } } });

    /// <summary>An OpenAI chat completion that calls one tool.</summary>
    public static string OpenAiToolCall(string id, string name, object arguments) =>
        JsonSerializer.Serialize(new
        {
            choices = new[]
            {
                new
                {
                    finish_reason = "tool_calls",
                    message = new
                    {
                        role = "assistant",
                        content = (string?)null,
                        tool_calls = new[] { new { id, type = "function", function = new { name, arguments = JsonSerializer.Serialize(arguments) } } },
                    },
                },
            },
        });

    /// <summary>An Anthropic Messages API response.</summary>
    public static string Claude(string stopReason, params object[] content) =>
        JsonSerializer.Serialize(new
        {
            id = "msg_test",
            type = "message",
            role = "assistant",
            model = "claude-opus-5-5",
            content,
            stop_reason = stopReason,
            stop_sequence = (string?)null,
            usage = new { input_tokens = 10, output_tokens = 10 },
        });

    private static int FreePort()
    {
        using var socket = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        return ((IPEndPoint)socket.LocalEndpoint).Port;
    }
}

public sealed class AiFeatureTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-ai-").FullName;

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    // ---- Detect sections ----

    [Fact]
    public void Sections_are_rebuilt_from_the_original_lines_with_chords_kept_together()
    {
        const string lyrics = "Old title\nG     C\nAmazing grace how sweet\nthe sound\n\nMy chains are gone\nI've been set free\nAmazing grace again\nonce more";
        var lines = SectionDetector.ContentLines(lyrics);
        Assert.Equal(8, lines.Count); // "Old title" is not a section title, so it stays a lyric line.

        // The AI starts the verse at the lyric line (3), not at its chords (2): the chords go along.
        var reply = Json("""{"sections":[{"title":"Intro","start":1},{"title":"Verse 1","start":3},{"title":"chorus","start":5},{"title":"Verse 2","start":99},{"title":"Verse 2","start":7}],"sequence":"I V1 C V2 C X9"}""");
        var result = SectionDetector.Apply(lines, reply);

        Assert.Equal("Intro\nOld title\n\nVerse 1\nG     C\nAmazing grace how sweet\nthe sound\n\nchorus\nMy chains are gone\nI've been set free\n\nVerse 2\nAmazing grace again\nonce more", result.Lyrics);
        Assert.Equal("I V1 C V2 C", result.Sequence);
        Assert.Equal(4, result.SectionCount);

        // Every original line is still there, in order.
        var kept = result.Lyrics.Split('\n').Where(l => l.Length > 0 && !Core.Lyrics.LineTypeChecker.IsTitle(l)).ToList();
        Assert.Equal(lines, kept);
    }

    [Fact]
    public void Old_titles_are_replaced_and_a_late_first_section_keeps_the_lines_before_it()
    {
        var lines = SectionDetector.ContentLines("Verse 1\nOne\nTwo\n\nChorus\nThree");
        Assert.Equal(["One", "Two", "Three"], lines);
        var result = SectionDetector.Apply(lines, Json("""{"sections":[{"title":"Not a title","start":2}],"sequence":""}"""));
        Assert.Equal("One\n\nVerse\nTwo\nThree", result.Lyrics);
        Assert.Equal(string.Empty, result.Sequence);
    }

    [Fact]
    public void Comments_are_kept_when_sections_are_found_and_do_not_hide_a_title()
    {
        var lines = SectionDetector.ContentLines("{wait}\nVerse 1 {only piano}\nOne\n\n{the chorus\nby the choir}\nChorus\nTwo {softly}");
        Assert.Equal(["{wait}", "{only piano}", "One", "{the chorus by the choir}", "Two {softly}"], lines);
        var result = SectionDetector.Apply(lines, Json("""{"sections":[{"title":"Verse 1","start":1},{"title":"Chorus","start":4}]}"""));
        Assert.Equal("Verse 1\n{wait}\n{only piano}\nOne\n\nChorus\n{the chorus by the choir}\nTwo {softly}", result.Lyrics);
    }

    [Fact]
    public void Lyric_lines_that_start_with_a_section_word_are_never_dropped()
    {
        const string lyrics = "Verses of praise we bring to You\nEnding all our sorrow\nTag along the narrow way\nWe will sing forever\n\n[Chorus 2]\nRefrain words we sing";
        var lines = SectionDetector.ContentLines(lyrics);
        Assert.Equal(["Verses of praise we bring to You", "Ending all our sorrow", "Tag along the narrow way", "We will sing forever", "Refrain words we sing"], lines);

        var result = SectionDetector.Apply(lines, Json("""{"sections":[{"title":"Chorus","start":5}]}"""));
        Assert.Equal("Verses of praise we bring to You\nEnding all our sorrow\nTag along the narrow way\nWe will sing forever\n\nChorus\nRefrain words we sing", result.Lyrics);
        Assert.Equal(lines.Count, Core.Lyrics.LyricsParser.Parse(result.Lyrics).Sum(s => s.Lines.Count));

        // Untitled lines that open with a short line the parser takes for a title get a real title, or that line would vanish.
        var tagged = SectionDetector.ContentLines("Tag along\nWe will sing\n\nRefrain words we sing");
        var safe = SectionDetector.Apply(tagged, Json("""{"sections":[{"title":"Chorus","start":3}]}"""));
        Assert.Equal("Verse\nTag along\nWe will sing\n\nChorus\nRefrain words we sing", safe.Lyrics);
        Assert.Equal(tagged.Count, Core.Lyrics.LyricsParser.Parse(safe.Lyrics).Sum(s => s.Lines.Count));
    }

    [Theory]
    [InlineData("Verse 1", true)]
    [InlineData("[Chorus 2]", true)]
    [InlineData("Pre-Chorus x2", true)]
    [InlineData("Bridge:", true)]
    [InlineData("Refrein", true)]
    [InlineData("Verse 2b", true)]
    [InlineData("Verses of praise", false)]
    [InlineData("Ending all our sorrow", false)]
    [InlineData("Coronation day", false)]
    public void Bare_titles_are_told_apart_from_lyrics(string line, bool expected) =>
        Assert.Equal(expected, Core.Lyrics.LineTypeChecker.IsBareTitle(line));

    [Fact]
    public async Task A_translation_without_the_sections_is_refused()
    {
        Assert.True(LyricsTranslator.KeepsSections("Verse 1\nA\n\nChorus\nB", "Verse 1\nX\n\nChorus\nY"));
        Assert.False(LyricsTranslator.KeepsSections("Verse 1\nA\n\nChorus\nB", "Sure! Here you go."));
        Assert.True(LyricsTranslator.KeepsSections("A\nB", "X\nY"));

        using var server = new FakeAiServer(FakeAiServer.OpenAiText("Sure! Here you go, no sections at all."));
        var config = new AiConfig(AiProvider.Custom, null, "test", server.OpenAiBase);
        await Assert.ThrowsAsync<AiException>(() => LyricsTranslator.TranslateAsync(config, "Into {language}.", "Verse 1\nA\n\nChorus\nB", "Deutsch", "T", "", TestContext.Current.CancellationToken));
    }

    [Fact]
    public void An_answer_without_usable_sections_is_refused()
    {
        Assert.Throws<AiException>(() => SectionDetector.Apply(["One"], Json("""{"sections":[{"title":"Verse 1","start":5}]}""")));
        Assert.Throws<AiException>(() => AiClient.ParseJsonObject("Sorry, I can't."));
        Assert.Equal(3, AiClient.ParseJsonObject("```json\n{\"a\": 3}\n```").GetProperty("a").GetInt32());
    }

    [Fact]
    public async Task Detect_sections_over_an_openai_compatible_server()
    {
        using var server = new FakeAiServer(FakeAiServer.OpenAiText("""{"sections":[{"title":"Verse 1","start":1},{"title":"Chorus","start":2}],"sequence":"V1 C V1"}"""));
        var config = new AiConfig(AiProvider.Custom, null, "test", server.OpenAiBase);
        var result = await SectionDetector.DetectAsync(config, "first line\n\nsecond line", TestContext.Current.CancellationToken);
        Assert.Equal("Verse 1\nfirst line\n\nChorus\nsecond line", result.Lyrics);
        Assert.Equal("V1 C V1", result.Sequence);
        Assert.Contains("1: first line\\n2: second line", server.Requests[0].Body, StringComparison.Ordinal);
    }

    // ---- Song from pictures ----

    [Fact]
    public void A_read_song_takes_only_what_the_answer_gives()
    {
        var song = SongReader.ToSong(Json("""{"title":"Be Thou My Vision","author":"","copyright":"Public domain","ccli":"","lyrics":"Verse 1\r\nBe Thou my vision\r\n\r\nVerse 2\r\nBe Thou my wisdom"}"""));
        Assert.Equal("Be Thou My Vision", song.Title);
        Assert.Equal(string.Empty, song.Author);
        Assert.Equal("Public domain", song.Copyright);
        Assert.Equal("Verse 1\nBe Thou my vision\n\nVerse 2\nBe Thou my wisdom", song.Lyrics);

        var untitled = SongReader.ToSong(Json("""{"lyrics":"Verse 1\nBe Thou my vision"}"""));
        Assert.Equal("Be Thou my vision", untitled.Title);

        var error = Assert.Throws<AiException>(() => SongReader.ToSong(Json("""{"error":"This is a shopping list."}""")));
        Assert.Contains("This is a shopping list.", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pictures_are_sent_as_images_to_an_openai_compatible_server()
    {
        using var server = new FakeAiServer(FakeAiServer.OpenAiText("""{"title":"Song","lyrics":"Verse 1\nLine"}"""));
        var config = new AiConfig(AiProvider.Custom, null, "vision", server.OpenAiBase);
        var song = await SongReader.ReadAsync(config, [new AiImage([1, 2, 3], "image/png")], TestContext.Current.CancellationToken);
        Assert.Equal("Song", song.Title);
        using var request = JsonDocument.Parse(server.Requests[0].Body);
        var content = request.RootElement.GetProperty("messages")[1].GetProperty("content");
        Assert.Equal("data:image/png;base64,AQID", content[0].GetProperty("image_url").GetProperty("url").GetString());
        Assert.Equal("text", content[1].GetProperty("type").GetString());
    }

    [Fact]
    public async Task Pictures_are_sent_as_images_to_claude()
    {
        using var server = new FakeAiServer(FakeAiServer.Claude("end_turn", new { type = "text", text = """{"title":"Song","lyrics":"Verse 1\nLine"}""" }));
        var config = new AiConfig(AiProvider.Claude, "sk-ant-test", "", server.ClaudeBase);
        var song = await SongReader.ReadAsync(config, [new AiImage([1, 2, 3], "image/png")], TestContext.Current.CancellationToken);
        Assert.Equal("Song", song.Title);
        Assert.Equal("/v1/messages", server.Requests[0].Path);
        using var request = JsonDocument.Parse(server.Requests[0].Body);
        Assert.Equal("claude-opus-5-5", request.RootElement.GetProperty("model").GetString());
        Assert.Equal("default", request.RootElement.GetProperty("fallbacks").GetString());
        Assert.False(request.RootElement.TryGetProperty("tools", out _), request.RootElement.GetRawText());
        var content = request.RootElement.GetProperty("messages")[0].GetProperty("content");
        Assert.Equal("image", content[0].GetProperty("type").GetString());
        Assert.Equal("AQID", content[0].GetProperty("source").GetProperty("data").GetString());
    }

    // ---- Tool loops ----

    private static AiTool EchoTool(List<string> calls) => new(
        "echo",
        "Repeats the text.",
        Json("""{"type":"object","properties":{"text":{"type":"string"}},"required":["text"]}"""),
        (input, _) =>
        {
            var text = input.GetProperty("text").GetString()!;
            calls.Add(text);
            return text == "bad" ? throw new AiToolException("bad is not allowed") : Task.FromResult("echo: " + text);
        });

    [Fact]
    public async Task Claude_tool_calls_run_and_their_results_go_back()
    {
        using var server = new FakeAiServer(
            FakeAiServer.Claude("tool_use",
                new { type = "text", text = "Let me check." },
                new { type = "tool_use", id = "toolu_1", name = "echo", input = new { text = "hi" } },
                new { type = "tool_use", id = "toolu_2", name = "echo", input = new { text = "bad" } }),
            FakeAiServer.Claude("end_turn", new { type = "text", text = "Done." }));
        var calls = new List<string>();
        var config = new AiConfig(AiProvider.Claude, "sk-ant-test", "claude-haiku-5-5", server.ClaudeBase);
        var reply = await AiClient.RunWithToolsAsync(config, "Be brief.", "Say hi.", [EchoTool(calls)], TestContext.Current.CancellationToken);

        Assert.Equal("Done.", reply);
        Assert.Equal(["hi", "bad"], calls);
        using var first = JsonDocument.Parse(server.Requests[0].Body);
        Assert.Equal("echo", first.RootElement.GetProperty("tools")[0].GetProperty("name").GetString());
        Assert.Equal("string", first.RootElement.GetProperty("tools")[0].GetProperty("input_schema").GetProperty("properties").GetProperty("text").GetProperty("type").GetString());
        Assert.False(first.RootElement.TryGetProperty("fallbacks", out _), first.RootElement.GetRawText()); // Haiku has no server-side fallback.

        using var second = JsonDocument.Parse(server.Requests[1].Body);
        var messages = second.RootElement.GetProperty("messages");
        Assert.Equal(3, messages.GetArrayLength());
        Assert.Equal("tool_use", messages[1].GetProperty("content")[1].GetProperty("type").GetString());
        var results = messages[2].GetProperty("content");
        Assert.Equal("toolu_1", results[0].GetProperty("tool_use_id").GetString());
        Assert.Equal("echo: hi", results[0].GetProperty("content").GetString());
        Assert.True(results[1].GetProperty("is_error").GetBoolean());
        Assert.Equal("bad is not allowed", results[1].GetProperty("content").GetString());
    }

    [Fact]
    public async Task Openai_tool_calls_run_and_their_results_go_back()
    {
        using var server = new FakeAiServer(
            FakeAiServer.OpenAiToolCall("call_1", "echo", new { text = "hi" }),
            FakeAiServer.OpenAiToolCall("call_2", "missing_tool", new { }),
            FakeAiServer.OpenAiText("Done."));
        var calls = new List<string>();
        var config = new AiConfig(AiProvider.Custom, null, "test", server.OpenAiBase);
        var reply = await AiClient.RunWithToolsAsync(config, "Be brief.", "Say hi.", [EchoTool(calls)], TestContext.Current.CancellationToken);

        Assert.Equal("Done.", reply);
        Assert.Equal(["hi"], calls);
        using var last = JsonDocument.Parse(server.Requests[2].Body);
        var messages = last.RootElement.GetProperty("messages");
        Assert.Equal("tool", messages[3].GetProperty("role").GetString());
        Assert.Equal("call_1", messages[3].GetProperty("tool_call_id").GetString());
        Assert.Equal("echo: hi", messages[3].GetProperty("content").GetString());
        Assert.StartsWith("Error: There is no tool named", messages[5].GetProperty("content").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Service_errors_become_messages_for_the_user()
    {
        using var server = new FakeAiServer("""{"error":{"message":"model 'nope' not found"}}""");
        var config = new AiConfig(AiProvider.Custom, null, "nope", server.OpenAiBase);
        // The fake answers 200 with an error body and no choices: that must still be reported, not crash.
        var error = await Assert.ThrowsAsync<AiException>(() => AiClient.CompleteAsync(config, "x", "y", cancellationToken: TestContext.Current.CancellationToken));
        Assert.False(string.IsNullOrWhiteSpace(error.Message));

        var unreachable = new AiConfig(AiProvider.Custom, null, "m", new Uri("http://127.0.0.1:1/v1"));
        await Assert.ThrowsAsync<AiException>(() => AiClient.CompleteAsync(unreachable, "x", "y", cancellationToken: TestContext.Current.CancellationToken));
    }

    // ---- Schedule from an order of service ----

    [Fact]
    public async Task The_assistant_builds_a_schedule_with_the_library_tools()
    {
        var ct = TestContext.Current.CancellationToken;
        using var songs = new SongRepository(Path.Combine(_dir, "db.sqlite"));
        await songs.InitialiseAsync(ct);
        var grace = new Song { Title = "Amazing Grace", Lyrics = "Verse 1\nAmazing grace" };
        await songs.SaveAsync(grace, ct);
        var library = new CantibeamLibrary(new AppPaths(_dir), songs, () => Task.FromResult(new BibleLibrary()), () => new AppSettings());

        using var server = new FakeAiServer(
            FakeAiServer.OpenAiToolCall("call_1", "search_songs", new { query = "Amazing Grace" }),
            FakeAiServer.OpenAiToolCall("call_2", "create_schedule", new { items = new object[] { new { type = "song", songId = 999 } } }),
            FakeAiServer.OpenAiToolCall("call_3", "create_schedule", new { items = new object[] { new { type = "text", title = "Welcome", text = "Welcome!" }, new { type = "song", songId = grace.Id } } }),
            FakeAiServer.OpenAiText("Added the welcome and Amazing Grace."));
        var steps = new List<AssistantStep>();
        var progress = new SynchronousProgress(steps);
        var config = new AiConfig(AiProvider.Custom, null, "test", server.OpenAiBase);

        var result = await ScheduleAssistant.BuildAsync(config, library, "1. Welcome\n2. Song: Amazing Grace", "English", progress, ct);

        Assert.NotNull(result.Schedule);
        Assert.Equal(["Welcome", "Amazing Grace"], result.Schedule.Items.Select(i => i.Title));
        Assert.IsType<SongItem>(result.Schedule.Items[1]);
        Assert.Equal("Added the welcome and Amazing Grace.", result.Report);
        Assert.Equal(["search_songs", "create_schedule", "create_schedule"], steps.Select(s => s.Tool));
        Assert.Equal("Amazing Grace", steps[0].Detail);

        // The tools are described with their parameters, and results and errors go back to the AI.
        using var first = JsonDocument.Parse(server.Requests[0].Body);
        var tools = first.RootElement.GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("function")).ToList();
        Assert.Equal(["search_songs", "get_song", "list_bibles", "get_bible_passage", "list_themes", "create_schedule"], tools.Select(t => t.GetProperty("name").GetString()));
        Assert.True(tools[5].GetProperty("parameters").GetProperty("properties").TryGetProperty("items", out _), tools[5].GetRawText());
        Assert.Contains("English", first.RootElement.GetProperty("messages")[0].GetProperty("content").GetString(), StringComparison.Ordinal);

        using var second = JsonDocument.Parse(server.Requests[1].Body);
        Assert.Contains("Amazing Grace", second.RootElement.GetProperty("messages")[3].GetProperty("content").GetString(), StringComparison.Ordinal);
        using var third = JsonDocument.Parse(server.Requests[2].Body);
        Assert.StartsWith("Error: Nothing was made", third.RootElement.GetProperty("messages")[5].GetProperty("content").GetString(), StringComparison.Ordinal);
    }

    private sealed class SynchronousProgress(List<AssistantStep> steps) : IProgress<AssistantStep>
    {
        public void Report(AssistantStep value) => steps.Add(value);
    }
}
