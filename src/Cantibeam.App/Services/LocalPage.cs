using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Cantibeam.App.Services;

/// <summary>
/// One web page on an address of this computer only. YouTube plays a video only in a page that says where it comes
/// from, and a page handed to the browser as text does not.
/// </summary>
public sealed class LocalPage : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly byte[] _answer;

    public LocalPage(string html)
    {
        var body = Encoding.UTF8.GetBytes(html);
        _answer = [.. Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n"), .. body];
        _listener.Start();
        Address = new Uri($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/");
        _ = ServeAsync();
    }

    public Uri Address { get; }

    private async Task ServeAsync()
    {
        while (true)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                _ = AnswerAsync(client);
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or InvalidOperationException)
            {
                return; // Closed.
            }
        }
    }

    // The same page for every question, so the question is read only to its end.
    private async Task AnswerAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                var stream = client.GetStream();
                var buffer = new byte[16384];
                var length = 0;
                while (length < buffer.Length && buffer.AsSpan(0, length).IndexOf("\r\n\r\n"u8) < 0)
                {
                    var read = await stream.ReadAsync(buffer.AsMemory(length), limit.Token).ConfigureAwait(false);
                    if (read == 0)
                    {
                        return;
                    }

                    length += read;
                }

                await stream.WriteAsync(_answer, limit.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
            {
                // The browser went away.
            }
        }
    }

    public void Dispose() => _listener.Stop();
}
