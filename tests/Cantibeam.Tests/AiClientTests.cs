using System.Net;
using System.Text.Json;
using System.Text;
using Cantibeam.Ai;
using Cantibeam.Core.Security;
using Cantibeam.Core.Settings;

namespace Cantibeam.Tests;

/// <summary>A stand-in AI server that answers with scripted status codes, headers and bodies.</summary>
internal sealed class ScriptedAiServer : IDisposable
{
    private readonly HttpListener _listener = new();

    public ScriptedAiServer(params (int Status, string Body)[] replies)
    {
        Port = FreePort();
        _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
        _listener.Start();
        _ = Task.Run(async () =>
        {
            foreach (var (status, body) in replies)
            {
                var context = await _listener.GetContextAsync();
                using (var reader = new StreamReader(context.Request.InputStream))
                {
                    Requests.Add(await reader.ReadToEndAsync());
                }

                context.Response.StatusCode = status;
                context.Response.ContentType = body.StartsWith('<') ? "text/html" : "application/json";
                context.Response.Headers["x-should-retry"] = "false";
                var bytes = Encoding.UTF8.GetBytes(body);
                await context.Response.OutputStream.WriteAsync(bytes);
                context.Response.Close();
            }
        });
    }

    public int Port { get; }

    public List<string> Requests { get; } = [];

    public AiConfig OpenAi => new(AiProvider.Custom, "sk-test", "model", new Uri($"http://127.0.0.1:{Port}/v1/"));

    public AiConfig Claude => new(AiProvider.Claude, "sk-ant-test", "claude-opus-5-5", new Uri($"http://127.0.0.1:{Port}/"));

    public void Dispose() => _listener.Close();

    private static int FreePort()
    {
        using var socket = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        return ((IPEndPoint)socket.LocalEndpoint).Port;
    }
}

/// <summary>How the AI client turns service answers and failures into replies and messages for the user.</summary>
public sealed class AiClientTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string OpenAiAnswer(string? finish, object? message) =>
        JsonSerializer.Serialize(new { choices = new[] { new { finish_reason = finish, message } } });

    private static AiTool Echo(List<string> calls) => new(
        "echo",
        "Repeats the text.",
        JsonElement.Parse("""{"type":"object","properties":{"text":{"type":"string"}}}"""),
        (input, _) =>
        {
            calls.Add(input.GetRawText());
            return Task.FromResult("ok");
        });

    // ---- Providers ----

    [Theory]
    [InlineData(AiProvider.Claude, "claude-opus-5-5", null, "https://console.anthropic.com/settings/keys")]
    [InlineData(AiProvider.OpenAI, "gpt-5", "https://api.openai.com/v1/", "https://platform.openai.com/api-keys")]
    [InlineData(AiProvider.Gemini, "gemini-2.5-flash", "https://generativelanguage.googleapis.com/v1beta/openai/", "https://aistudio.google.com/apikey")]
    [InlineData(AiProvider.DeepSeek, "deepseek-chat", "https://api.deepseek.com/", "https://platform.deepseek.com/api_keys")]
    [InlineData(AiProvider.Mistral, "mistral-large-latest", "https://api.mistral.ai/v1/", "https://console.mistral.ai/api-keys")]
    [InlineData(AiProvider.OpenRouter, "openrouter/auto", "https://openrouter.ai/api/v1/", "https://openrouter.ai/keys")]
    public void Hosted_services_have_a_default_model_an_address_and_a_key_page(AiProvider provider, string model, string? address, string keyPage)
    {
        Assert.Equal(model, AiProviders.DefaultModel(provider));
        Assert.Equal(address, AiProviders.OpenAiCompatibleBase(provider)?.AbsoluteUri);
        Assert.Equal(keyPage, AiProviders.KeyPage(provider));
        Assert.True(AiProviders.NeedsKey(provider));
        Assert.Equal(model, new AiConfig(provider, null, "  ", null).EffectiveModel);
        Assert.Equal("mine", new AiConfig(provider, null, " mine ", null).EffectiveModel);
    }

    [Theory]
    [InlineData(AiProvider.None)]
    [InlineData(AiProvider.Custom)]
    public void Local_or_no_services_have_no_defaults_and_need_no_key(AiProvider provider)
    {
        Assert.Equal(string.Empty, AiProviders.DefaultModel(provider));
        Assert.Null(AiProviders.OpenAiCompatibleBase(provider));
        Assert.Null(AiProviders.KeyPage(provider));
        Assert.False(AiProviders.NeedsKey(provider));
    }

    [Fact]
    public async Task Without_a_service_or_address_nothing_is_sent()
    {
        var none = await Assert.ThrowsAsync<AiException>(() => AiClient.CompleteAsync(new AiConfig(AiProvider.None, null, "", null), "i", "m", cancellationToken: Ct));
        Assert.Equal("No AI service is set in the options.", none.Message);

        var custom = await Assert.ThrowsAsync<AiException>(() => AiClient.CompleteAsync(new AiConfig(AiProvider.Custom, null, "m", null), "i", "m", cancellationToken: Ct));
        Assert.Equal("Set the server address of the AI service in the options.", custom.Message);
    }

    // ---- OpenAI-compatible answers ----

    public static TheoryData<int, string, string> OpenAiFailures => new()
    {
        { 401, "{}", "The API key was not accepted. Check it in Options, AI." },
        { 403, "{}", "The API key was not accepted. Check it in Options, AI." },
        { 429, "{}", "The AI service is busy or the account's limit is reached. Try again later." },
        { 200, "<html>Welcome to my router</html>", "The server did not answer like an AI service. Check the server address in Options, AI." },
        { 502, "<html>Bad gateway</html>", "The AI service reported an error: HTTP 502" },
        { 400, """{"error":"model is required"}""", "The AI service reported an error: model is required" },
        { 500, "{}", "The AI service reported an error: HTTP 500" },
        { 200, "null", "The AI service reported an error: HTTP 200" },
        { 200, """{"choices":[{"finish_reason":"content_filter","message":{"content":"x"}}]}""", "The AI service declined this request." },
        { 200, """{"choices":[{"finish_reason":"length","message":{"content":"cut"}}]}""", "The AI service's answer was too long and was cut off." },
        { 200, """{"choices":[]}""", "The AI service reported an error: no message" },
    };

    [Theory]
    [MemberData(nameof(OpenAiFailures))]
    public async Task Openai_compatible_failures_become_messages_for_the_user(int status, string body, string expected)
    {
        using var server = new ScriptedAiServer((status, body));
        var error = await Assert.ThrowsAsync<AiException>(() => AiClient.CompleteAsync(server.OpenAi, "i", "m", cancellationToken: Ct));
        Assert.Equal(expected, error.Message);
    }

    [Fact]
    public async Task Addresses_the_filter_refuses_are_never_connected_to()
    {
        using var server = new ScriptedAiServer((200, """{"choices":[{"finish_reason":"stop","message":{"role":"assistant","content":"Hi"}}]}"""));
        var refused = await Assert.ThrowsAsync<AiException>(() => AiClient.CompleteAsync(server.OpenAi with { AllowAddress = _ => false }, "i", "m", cancellationToken: Ct));
        Assert.Contains("does not allow the AI service's address", refused.Message, StringComparison.Ordinal);
        Assert.Equal("Hi", await AiClient.CompleteAsync(server.OpenAi with { AllowAddress = IPAddress.IsLoopback }, "i", "m", cancellationToken: Ct));
    }

    [Theory]
    [InlineData("""{"role":"assistant","content":[{"type":"text","text":"Hello "},{"type":"text","text":"there"},{"type":"image"}]}""", "Hello there")]
    [InlineData("""{"role":"assistant","content":null}""", "")]
    [InlineData("""{"role":"assistant","content":"Plain"}""", "Plain")]
    public async Task Openai_content_may_be_text_parts_or_missing(string message, string expected)
    {
        using var server = new ScriptedAiServer((200, $$"""{"choices":[{"finish_reason":"stop","message":{{message}}}]}"""));
        Assert.Equal(expected, await AiClient.CompleteAsync(server.OpenAi, "i", "m", cancellationToken: Ct));
    }

    [Fact]
    public async Task Openai_tool_arguments_may_be_objects_empty_or_broken()
    {
        var calls = new List<string>();
        var toolCalls = new object[]
        {
            new { id = "a", type = "function", function = new { name = "echo", arguments = (object)new { text = "object" } } },
            new { id = "b", type = "function", function = new { name = "echo", arguments = (object)"" } },
            new { id = "c", type = "function", function = new { name = "echo", arguments = (object)"{not json" } },
        };
        using var server = new ScriptedAiServer(
            (200, OpenAiAnswer("tool_calls", new { role = "assistant", content = (string?)null, tool_calls = toolCalls })),
            (200, OpenAiAnswer("stop", new { role = "assistant", content = "Done" })));

        var reply = await AiClient.RunWithToolsAsync(server.OpenAi, "i", "m", [Echo(calls)], Ct);

        Assert.Equal("Done", reply);
        Assert.Equal(["""{"text":"object"}""", "{}"], calls);
        using var last = JsonDocument.Parse(server.Requests[1]);
        var messages = last.RootElement.GetProperty("messages");
        Assert.Equal("ok", messages[3].GetProperty("content").GetString());
        Assert.Equal("ok", messages[4].GetProperty("content").GetString());
        Assert.Equal("Error: the arguments were not valid JSON.", messages[5].GetProperty("content").GetString());
    }

    [Fact]
    public async Task A_model_that_keeps_calling_tools_is_stopped()
    {
        var toolCall = OpenAiAnswer("tool_calls", new { role = "assistant", tool_calls = new[] { new { id = "x", type = "function", function = new { name = "echo", arguments = "{}" } } } });
        using var server = new ScriptedAiServer([.. Enumerable.Repeat((200, toolCall), AiClient.MaxToolRounds + 1)]);
        var calls = new List<string>();

        var error = await Assert.ThrowsAsync<AiException>(() => AiClient.RunWithToolsAsync(server.OpenAi, "i", "m", [Echo(calls)], Ct));

        Assert.Equal("The AI service needed too many steps and was stopped.", error.Message);
        Assert.Equal(AiClient.MaxToolRounds + 1, calls.Count);
    }

    // ---- Claude answers ----

    [Fact]
    public async Task Claude_refusals_and_cut_off_answers_are_reported()
    {
        using (var refusal = new ScriptedAiServer((200, FakeAiServer.Claude("refusal", new { type = "text", text = "" }))))
        {
            var error = await Assert.ThrowsAsync<AiException>(() => AiClient.CompleteAsync(refusal.Claude, "i", "m", cancellationToken: Ct));
            Assert.Equal("The AI service declined this request.", error.Message);
        }

        using (var cut = new ScriptedAiServer((200, FakeAiServer.Claude("max_tokens", new { type = "text", text = "Half an ans" }))))
        {
            var error = await Assert.ThrowsAsync<AiException>(() => AiClient.CompleteAsync(cut.Claude, "i", "m", cancellationToken: Ct));
            Assert.Equal("The AI service's answer was too long and was cut off.", error.Message);
        }
    }

    [Fact]
    public async Task Claude_paused_turns_are_continued()
    {
        using var server = new ScriptedAiServer(
            (200, FakeAiServer.Claude("pause_turn", new { type = "text", text = "Working" })),
            (200, FakeAiServer.Claude("end_turn", new { type = "text", text = "Finished" })));

        var reply = await AiClient.CompleteAsync(server.Claude, "i", "m", cancellationToken: Ct);

        Assert.Equal("Finished", reply);
        using var second = JsonDocument.Parse(server.Requests[1]);
        var messages = second.RootElement.GetProperty("messages");
        Assert.Equal(2, messages.GetArrayLength());
        Assert.Equal("Working", messages[1].GetProperty("content")[0].GetProperty("text").GetString());
    }

    [Theory]
    [InlineData(401, "The API key was not accepted. Check it in Options, AI.")]
    [InlineData(429, "The AI service is busy or the account's limit is reached. Try again later.")]
    public async Task Claude_service_errors_become_messages_for_the_user(int status, string expected)
    {
        using var server = new ScriptedAiServer((status, """{"type":"error","error":{"type":"x","message":"nope"}}"""));
        var error = await Assert.ThrowsAsync<AiException>(() => AiClient.CompleteAsync(server.Claude, "i", "m", cancellationToken: Ct));
        Assert.Equal(expected, error.Message);
    }

    [Fact]
    public async Task Other_claude_errors_name_the_problem()
    {
        using var server = new ScriptedAiServer((400, """{"type":"error","error":{"type":"invalid_request_error","message":"bad model"}}"""));
        var error = await Assert.ThrowsAsync<AiException>(() => AiClient.CompleteAsync(server.Claude, "i", "m", cancellationToken: Ct));
        Assert.StartsWith("The AI service reported an error: ", error.Message, StringComparison.Ordinal);
    }

    // ---- Reading answers ----

    [Theory]
    [InlineData("no braces")]
    [InlineData("} backwards {")]
    [InlineData("{ not: json }")]
    public void Answers_without_a_json_object_are_refused(string reply)
    {
        var error = Assert.Throws<AiException>(() => AiClient.ParseJsonObject(reply));
        Assert.Equal("The AI service's answer could not be read.", error.Message);
    }

    [Fact]
    public void String_properties_are_trimmed_and_others_are_empty()
    {
        using var document = JsonDocument.Parse("""{"a":" text ","b":3}""");
        Assert.Equal("text", AiClient.GetString(document.RootElement, "a"));
        Assert.Equal(string.Empty, AiClient.GetString(document.RootElement, "b"));
        Assert.Equal(string.Empty, AiClient.GetString(document.RootElement, "c"));
        Assert.Equal(string.Empty, AiClient.GetString(document.RootElement.GetProperty("b"), "a"));
    }

    [Fact]
    public void Exceptions_keep_their_message_and_cause()
    {
        var cause = new InvalidOperationException("cause");
        Assert.Same(cause, new AiException("m", cause).InnerException);
        Assert.Same(cause, new AiToolException("m", cause).InnerException);
        Assert.Equal("m", new AiToolException("m").Message);
        Assert.NotNull(new AiException().Message);
        Assert.NotNull(new AiToolException().Message);
    }

    // ---- Keys ----

    [Fact]
    public void Protected_keys_round_trip_and_damaged_ones_read_as_null()
    {
        var stored = ApiKeyProtector.Protect("sk-secret");
        Assert.DoesNotContain("sk-secret", stored, StringComparison.Ordinal);
        Assert.Equal("sk-secret", ApiKeyProtector.Unprotect(stored));

        Assert.Equal("plain key", ApiKeyProtector.Unprotect("plain:" + Convert.ToBase64String(Encoding.UTF8.GetBytes("plain key"))));
        Assert.Null(ApiKeyProtector.Unprotect(null));
        Assert.Null(ApiKeyProtector.Unprotect(""));
        Assert.Null(ApiKeyProtector.Unprotect("plain:not base64!"));
        Assert.Null(ApiKeyProtector.Unprotect("unknown:abc"));
        if (OperatingSystem.IsWindows())
        {
            Assert.Null(ApiKeyProtector.Unprotect("dpapi:" + Convert.ToBase64String([1, 2, 3, 4])));
        }

        Assert.Throws<ArgumentException>(() => ApiKeyProtector.Protect(""));
    }
}
