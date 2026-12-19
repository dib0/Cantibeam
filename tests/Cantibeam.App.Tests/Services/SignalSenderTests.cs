using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using Cantibeam.App.Services;
using Cantibeam.Core.Settings;

namespace Cantibeam.App.Tests.Services;

public class SignalSenderTests
{
    private sealed class Answer(HttpStatusCode status) : HttpMessageHandler
    {
        public string? Seen { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var content = request.Content;
            Seen = $"{request.Method} {request.RequestUri} {content?.Headers.ContentType?.MediaType} {(content is null ? "" : await content.ReadAsStringAsync(cancellationToken))}";
            return new HttpResponseMessage(status);
        }
    }

    [Fact]
    public async Task Osc_goes_over_udp()
    {
        using var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)receiver.Client.LocalEndPoint!).Port;
        using var sender = new SignalSender(() => null);
        var signal = Signal.Create("Cue", SignalKind.Osc, $"127.0.0.1:{port} /go 1")!;
        Assert.Null(await sender.SendAsync(signal));
        var got = await receiver.ReceiveAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(signal.AsOsc()!.ToBytes(), got.Buffer);
    }

    [Fact]
    public async Task A_web_request_is_sent_and_an_error_is_told()
    {
        using var ok = new Answer(HttpStatusCode.NoContent);
        using var sender = new SignalSender(() => null, ok);
        Assert.Null(await sender.SendAsync(Signal.Create("a", SignalKind.Http, "POST http://obs.local/scene {\"n\":1}")!));
        Assert.Equal("POST http://obs.local/scene application/json {\"n\":1}", ok.Seen);
        Assert.Null(await sender.SendAsync(Signal.Create("a", SignalKind.Http, "http://obs.local/go")!));
        Assert.StartsWith("GET http://obs.local/go", ok.Seen, StringComparison.Ordinal);

        using var bad = new Answer(HttpStatusCode.NotFound);
        using var failing = new SignalSender(() => null, bad);
        Assert.Equal("obs.local answered with error 404.", await failing.SendAsync(Signal.Create("a", SignalKind.Http, "PUT http://obs.local/go hello")!));
        Assert.Equal("The signal “a” is not set up correctly.", await failing.SendAsync(new Signal("a", SignalKind.Midi, "nonsense")));
    }

    [Fact]
    public async Task A_device_that_is_not_there_is_told()
    {
        using var sender = new SignalSender(() => "No such MIDI output");
        Assert.Equal("The MIDI output was not found.", await sender.SendAsync(Signal.Create("a", SignalKind.Midi, "note 1")!));

        var port = FakeAiServer.FreePort();
        Assert.StartsWith("The signal “a” could not be sent:", await sender.SendAsync(Signal.Create("a", SignalKind.Http, $"http://127.0.0.1:{port}/")!), StringComparison.Ordinal);
    }
}
