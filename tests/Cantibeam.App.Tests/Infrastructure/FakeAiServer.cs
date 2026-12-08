using System.Net;
using System.Text;
using System.Text.Json;

namespace Cantibeam.App.Tests;

/// <summary>A stand-in AI server (as in Cantibeam.Tests): answers each request with the next scripted reply and keeps the requests.</summary>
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

    public static int FreePort()
    {
        using var socket = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        return ((IPEndPoint)socket.LocalEndpoint).Port;
    }
}
