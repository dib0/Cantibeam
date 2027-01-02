using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Cantibeam.Portal.Tests;

/// <summary>An OpenAI-compatible chat server on the loopback address that answers every request with <see cref="Reply"/>.</summary>
internal sealed class FakeAiServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _stop = new();

    public FakeAiServer(string reply)
    {
        Reply = reply;
        var port = FreePort();
        BaseUrl = $"http://127.0.0.1:{port}/v1/";
        _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        _listener.Start();
        _ = Task.Run(LoopAsync);
    }

    public string Reply { get; set; }

    public string BaseUrl { get; }

    /// <summary>The model each request asked for, in order.</summary>
    public List<string> Models { get; } = [];

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Close();
        _stop.Dispose();
    }

    private async Task LoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
            {
                return;
            }

            using (var asked = await JsonDocument.ParseAsync(context.Request.InputStream))
            {
                lock (Models)
                {
                    Models.Add(asked.RootElement.TryGetProperty("model", out var model) ? model.GetString() ?? string.Empty : string.Empty);
                }
            }

            var body = JsonSerializer.Serialize(new { choices = new[] { new { finish_reason = "stop", message = new { role = "assistant", content = Reply } } } });
            var bytes = Encoding.UTF8.GetBytes(body);
            context.Response.ContentType = "application/json";
            await context.Response.OutputStream.WriteAsync(bytes);
            context.Response.Close();
        }
    }

    private static int FreePort()
    {
        using var socket = new TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        return ((IPEndPoint)socket.LocalEndpoint).Port;
    }
}
