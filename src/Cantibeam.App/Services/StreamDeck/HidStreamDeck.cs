using System.Diagnostics.CodeAnalysis;
using HidSharp;

namespace Cantibeam.App.Services.StreamDeck;

/// <summary>
/// Talks to a Stream Deck over USB HID, the way Elgato's own software does: pictures go out in 1024-byte reports,
/// key states come in as one byte a key, and the brightness is a feature report.
/// </summary>
// Not covered: needs a Stream Deck plugged in, which tests and CI do not have.
[ExcludeFromCodeCoverage]
public sealed class HidStreamDeck : IStreamDeckDevice
{
    private const int ImageReportLength = 1024;
    private const int ImageHeaderLength = 8;
    private const int KeyStateOffset = 4;

    private readonly HidStream _stream;
    private readonly Lock _writeGate = new();
    private readonly Thread _reader;
    private volatile bool _closed;

    private HidStreamDeck(HidStream stream, StreamDeckModel model)
    {
        _stream = stream;
        Model = model;
        _stream.ReadTimeout = Timeout.Infinite;
        _reader = new Thread(ReadKeys) { IsBackground = true, Name = "Stream Deck keys" };
        _reader.Start();
    }

    public StreamDeckModel Model { get; }

    public event Action<int>? KeyPressed;

    public event Action? Disconnected;

    /// <summary>Opens the first supported Stream Deck; null when none is plugged in or it is in use.</summary>
    public static HidStreamDeck? OpenFirst()
    {
        foreach (var device in DeviceList.Local.GetHidDevices(StreamDeckModel.VendorId))
        {
            if (StreamDeckModel.Find(device.ProductID) is not { } model)
            {
                continue;
            }

            try
            {
                if (device.TryOpen(out var stream))
                {
                    return new HidStreamDeck(stream, model);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Another program holds it; try the next one.
            }
        }

        return null;
    }

    public void SetBrightness(int percent)
    {
        var report = new byte[32];
        report[0] = 0x03;
        report[1] = 0x08;
        report[2] = (byte)Math.Clamp(percent, 0, 100);
        Send(() => _stream.SetFeature(report));
    }

    public void SetKeyImage(int key, byte[] jpeg)
    {
        ArgumentNullException.ThrowIfNull(jpeg);
        Send(() =>
        {
            var report = new byte[ImageReportLength];
            for (int page = 0, sent = 0; sent < jpeg.Length; page++)
            {
                var length = Math.Min(ImageReportLength - ImageHeaderLength, jpeg.Length - sent);
                Array.Clear(report);
                report[0] = 0x02;
                report[1] = 0x07;
                report[2] = (byte)key;
                report[3] = (byte)(sent + length == jpeg.Length ? 1 : 0);
                report[4] = (byte)(length & 0xFF);
                report[5] = (byte)(length >> 8);
                report[6] = (byte)(page & 0xFF);
                report[7] = (byte)(page >> 8);
                Array.Copy(jpeg, sent, report, ImageHeaderLength, length);
                _stream.Write(report);
                sent += length;
            }
        });
    }

    private void Send(Action write)
    {
        if (_closed)
        {
            return;
        }

        try
        {
            lock (_writeGate)
            {
                write();
            }
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or ObjectDisposedException)
        {
            Lost();
        }
    }

    private void ReadKeys()
    {
        var buffer = new byte[_stream.Device.GetMaxInputReportLength()];
        var down = new bool[Model.Keys];
        while (!_closed)
        {
            try
            {
                var read = _stream.Read(buffer);
                if (read < KeyStateOffset + Model.Keys || buffer[0] != 0x01)
                {
                    continue;
                }

                for (var key = 0; key < Model.Keys; key++)
                {
                    var pressed = buffer[KeyStateOffset + key] != 0;
                    if (pressed && !down[key])
                    {
                        KeyPressed?.Invoke(key);
                    }

                    down[key] = pressed;
                }
            }
            catch (TimeoutException)
            {
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                Lost();
                return;
            }
        }
    }

    private void Lost()
    {
        if (!_closed)
        {
            _closed = true;
            Disconnected?.Invoke();
        }
    }

    public void Dispose()
    {
        _closed = true;
        _stream.Dispose();
    }
}

/// <summary>Finds a real Stream Deck over USB.</summary>
[ExcludeFromCodeCoverage]
public sealed class HidStreamDeckFinder : IStreamDeckFinder
{
    public IStreamDeckDevice? Open() => HidStreamDeck.OpenFirst();
}
