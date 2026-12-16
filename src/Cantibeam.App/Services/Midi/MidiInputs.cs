using System.Runtime.InteropServices;

namespace Cantibeam.App.Services.Midi;

/// <summary>An open MIDI input; disposing it closes it.</summary>
public interface IMidiInput : IDisposable
{
    string Name { get; }
}

/// <summary>The MIDI inputs of this computer.</summary>
public interface IMidiInputs
{
    /// <summary>The names of the inputs, in the system's order.</summary>
    IReadOnlyList<string> Names();

    /// <summary>
    /// Opens the input by name (null or empty for the first one); <paramref name="message"/> gets each short message as
    /// status, data 1 and data 2, on a system thread. Null when there is no such input or it is in use.
    /// </summary>
    IMidiInput? Open(string? name, Action<int, int, int> message);
}

/// <summary>
/// MIDI input through Windows' own multimedia API (winmm), so no driver or extra program is needed. Other systems
/// have no MIDI input in Cantibeam yet: they find no devices.
/// </summary>
public sealed unsafe partial class WinMmMidiInputs : IMidiInputs
{
    private const uint CallbackFunction = 0x30000;
    private const uint MimData = 0x3C3;

    [StructLayout(LayoutKind.Sequential)]
    private struct MidiInCaps
    {
        public ushort Manufacturer;
        public ushort Product;
        public uint DriverVersion;
        public fixed char Name[32];
        public uint Support;
    }

    [LibraryImport("winmm.dll")]
    private static partial uint midiInGetNumDevs();

    [LibraryImport("winmm.dll")]
    private static partial uint midiInGetDevCapsW(nuint deviceId, MidiInCaps* caps, uint size);

    [LibraryImport("winmm.dll")]
    private static partial uint midiInOpen(out nint handle, uint deviceId, delegate* unmanaged<nint, uint, nint, nint, nint, void> callback, nint instance, uint flags);

    [LibraryImport("winmm.dll")]
    private static partial uint midiInStart(nint handle);

    [LibraryImport("winmm.dll")]
    private static partial uint midiInStop(nint handle);

    [LibraryImport("winmm.dll")]
    private static partial uint midiInReset(nint handle);

    [LibraryImport("winmm.dll")]
    private static partial uint midiInClose(nint handle);

    public IReadOnlyList<string> Names()
    {
        if (!OperatingSystem.IsWindows())
        {
            return [];
        }

        var names = new List<string>();
        try
        {
            var count = midiInGetNumDevs();
            for (uint i = 0; i < count && i < 64; i++)
            {
                MidiInCaps caps;
                names.Add(midiInGetDevCapsW(i, &caps, (uint)sizeof(MidiInCaps)) == 0 ? new string(caps.Name).TrimEnd('\0') : $"MIDI {i + 1}");
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return [];
        }

        return names;
    }

    public IMidiInput? Open(string? name, Action<int, int, int> message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var names = Names();
        var index = string.IsNullOrWhiteSpace(name) ? (names.Count > 0 ? 0 : -1) : names.ToList().FindIndex(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            return null;
        }

        var input = new Input(names[index], message);
        var handle = GCHandle.Alloc(input);
        if (midiInOpen(out var device, (uint)index, &OnMessage, GCHandle.ToIntPtr(handle), CallbackFunction) != 0)
        {
            handle.Free();
            return null;
        }

        input.Started(device, handle);
        if (midiInStart(device) != 0)
        {
            input.Dispose();
            return null;
        }

        return input;
    }

    [UnmanagedCallersOnly]
    private static void OnMessage(nint device, uint message, nint instance, nint data, nint time)
    {
        if (message != MimData || instance == 0)
        {
            return;
        }

        try
        {
            if (GCHandle.FromIntPtr(instance).Target is Input input)
            {
                var packed = (long)data;
                input.Receive((int)(packed & 0xFF), (int)((packed >> 8) & 0xFF), (int)((packed >> 16) & 0xFF));
            }
        }
        catch (InvalidOperationException)
        {
            // The input was closed while a message was on its way.
        }
    }

    private sealed class Input(string name, Action<int, int, int> message) : IMidiInput
    {
        private nint _device;
        private GCHandle _handle;

        public string Name => name;

        public void Started(nint device, GCHandle handle)
        {
            _device = device;
            _handle = handle;
        }

        public void Receive(int status, int data1, int data2) => message(status, data1, data2);

        public void Dispose()
        {
            if (_device != 0)
            {
                _ = midiInStop(_device);
                _ = midiInReset(_device);
                _ = midiInClose(_device);
                _device = 0;
            }

            if (_handle.IsAllocated)
            {
                _handle.Free();
            }
        }
    }
}
