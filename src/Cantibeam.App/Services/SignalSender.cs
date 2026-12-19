using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Cantibeam.Core.Settings;

namespace Cantibeam.App.Services;

/// <summary>Sends signals to other programs and devices.</summary>
public interface ISignalSender
{
    /// <summary>Sends a signal; null when it was sent, otherwise why not, in words for the user.</summary>
    Task<string?> SendAsync(Signal signal);
}

/// <summary>
/// Sends MIDI (Windows), OSC over UDP, and web requests. Every send runs off the UI thread and gives up after a few
/// seconds, so a device that is off never holds up the service.
/// </summary>
public sealed partial class SignalSender(Func<string?> midiDevice, HttpMessageHandler? handler = null) : ISignalSender, IDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);
    private readonly HttpClient _http = new(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = Limit };

    // A MIDI output can be open only once: signals sent together wait for each other.
    private readonly SemaphoreSlim _midiGate = new(1, 1);

    public Task<string?> SendAsync(Signal signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        return Task.Run(() => SendNowAsync(signal));
    }

    private async Task<string?> SendNowAsync(Signal signal)
    {
        try
        {
            return signal.Kind switch
            {
                SignalKind.Midi when signal.AsMidi() is { } midi => await SendMidiAsync(midi).ConfigureAwait(false),
                SignalKind.Osc when signal.AsOsc() is { } osc => await SendOscAsync(osc).ConfigureAwait(false),
                SignalKind.Http when signal.AsHttp() is { } http => await SendHttpAsync(http).ConfigureAwait(false),
                _ => Loc.F("The signal “{0}” is not set up correctly.", signal.Name),
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or SocketException or OperationCanceledException or InvalidOperationException or IOException)
        {
            return Loc.F("The signal “{0}” could not be sent: {1}", signal.Name, ex.Message);
        }
    }

    private static async Task<string?> SendOscAsync(OscSignal osc)
    {
        using var limit = new CancellationTokenSource(Limit);
        using var client = new UdpClient();
        await client.SendAsync(osc.ToBytes(), osc.Host, osc.Port, limit.Token).ConfigureAwait(false);
        return null;
    }

    private async Task<string?> SendHttpAsync(HttpSignal http)
    {
        using var request = new HttpRequestMessage(new HttpMethod(http.Method), http.Address);
        if (http.Body is { } body)
        {
            var isJson = body.StartsWith('{') || body.StartsWith('[');
            request.Content = new StringContent(body, Encoding.UTF8, isJson ? "application/json" : "text/plain");
        }

        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        return response.IsSuccessStatusCode ? null : Loc.F("{0} answered with error {1}.", http.Address.Host, (int)response.StatusCode);
    }

    // ---- MIDI (winmm) ----

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct MidiOutCaps
    {
        public ushort Manufacturer;
        public ushort Product;
        public uint DriverVersion;
        public fixed char Name[32];
        public ushort Technology;
        public ushort Voices;
        public ushort Notes;
        public ushort ChannelMask;
        public uint Support;
    }

    [LibraryImport("winmm.dll")]
    private static partial uint midiOutGetNumDevs();

    [LibraryImport("winmm.dll")]
    private static unsafe partial uint midiOutGetDevCapsW(nuint deviceId, MidiOutCaps* caps, uint size);

    [LibraryImport("winmm.dll")]
    private static partial uint midiOutOpen(out nint handle, uint deviceId, nint callback, nint instance, uint flags);

    [LibraryImport("winmm.dll")]
    private static partial uint midiOutShortMsg(nint handle, uint message);

    [LibraryImport("winmm.dll")]
    private static partial uint midiOutClose(nint handle);

    /// <summary>The MIDI outputs of this computer; none on other systems than Windows.</summary>
    public static unsafe IReadOnlyList<string> MidiOutputs()
    {
        if (!OperatingSystem.IsWindows())
        {
            return [];
        }

        var names = new List<string>();
        try
        {
            var count = midiOutGetNumDevs();
            for (uint i = 0; i < count && i < 64; i++)
            {
                MidiOutCaps caps;
                names.Add(midiOutGetDevCapsW(i, &caps, (uint)sizeof(MidiOutCaps)) == 0 ? new string(caps.Name) : $"MIDI {i + 1}");
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return [];
        }

        return names;
    }

    // Not covered: needs a MIDI output, which tests and CI do not have.
    [System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
    private async Task<string?> SendMidiAsync(MidiSignal midi)
    {
        var names = MidiOutputs().ToList();
        var name = midiDevice();
        var index = string.IsNullOrWhiteSpace(name) ? (names.Count > 0 ? 0 : -1) : names.FindIndex(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            return Loc.T("The MIDI output was not found.");
        }

        await _midiGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (midiOutOpen(out var device, (uint)index, 0, 0, 0) != 0)
            {
                return Loc.T("The MIDI output is in use by another program.");
            }

            try
            {
                var sent = midiOutShortMsg(device, (uint)(midi.Status | (midi.Data1 << 8) | (midi.Data2 << 16))) == 0;
                if (midi.IsNote)
                {
                    await Task.Delay(100).ConfigureAwait(false);
                    _ = midiOutShortMsg(device, (uint)((midi.Status & 0x0F) | 0x80 | (midi.Data1 << 8)));
                }

                return sent ? null : Loc.T("The MIDI output did not accept the message.");
            }
            finally
            {
                _ = midiOutClose(device);
            }
        }
        finally
        {
            _midiGate.Release();
        }
    }

    public void Dispose() => _http.Dispose();
}
