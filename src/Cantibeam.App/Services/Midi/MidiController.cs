using Avalonia.Threading;
using Cantibeam.App.ViewModels;
using Cantibeam.Core.Settings;

namespace Cantibeam.App.Services.Midi;

/// <summary>
/// Runs actions from a MIDI pad, keyboard or foot controller: each note or controller chosen in Options runs its
/// action, the same ones Stream Deck keys have. Every press is also announced through <see cref="Received"/>, so
/// Options can show which note a pad sends.
/// </summary>
public sealed class MidiController : IDisposable
{
    private readonly AppServices _services;
    private readonly MainWindowViewModel _vm;
    private readonly IMidiInputs _inputs;
    private readonly MidiPresses _presses = new();
    private IMidiInput? _input;
    private Dictionary<MidiTrigger, StreamDeckKey> _mappings = [];

    public MidiController(AppServices services, MainWindowViewModel vm, IMidiInputs inputs)
    {
        _services = services;
        _vm = vm;
        _inputs = inputs;
        vm.SettingsApplied += (_, _) => Apply();
    }

    /// <summary>A note or controller was pressed on the MIDI device in use; raised on the UI thread.</summary>
    public static event Action<MidiTrigger>? Received;

    /// <summary>Whether a MIDI input is open.</summary>
    public bool IsConnected => _input is not null;

    /// <summary>Opens, reopens or closes the MIDI input to match the settings.</summary>
    public void Apply()
    {
        var settings = _services.Settings;
        _input?.Dispose();
        _input = null;
        _mappings = settings.MidiMappings.Select(MidiMapping.Parse).OfType<MidiMapping>()
            .GroupBy(m => m.Trigger).ToDictionary(g => g.Key, g => g.Last().Key);
        if (!settings.MidiEnabled)
        {
            _vm.MidiStatus = string.Empty;
            return;
        }

        _input = _inputs.Open(settings.MidiDevice, (status, data1, data2) =>
        {
            if (_presses.Pressed(status, data1, data2) is { } trigger)
            {
                Dispatcher.UIThread.Post(() => Press(trigger));
            }
        });
        _vm.MidiStatus = _input is null ? Loc.T("MIDI: not found") : Loc.F("MIDI: {0}", _input.Name);
    }

    /// <summary>Runs what a note or controller does; for tests and the input's messages.</summary>
    public void Press(MidiTrigger trigger)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        Received?.Invoke(trigger);
        if (!_mappings.TryGetValue(trigger, out var key))
        {
            return;
        }

        RemoteCommand? command = key.Action switch
        {
            "none" => null,
            "item" => new RemoteCommand("item", key.ItemIndex ?? -1),
            "section" or "message" or "signal" or "music-play" => new RemoteCommand(key.Action, Text: key.Argument),
            _ => new RemoteCommand(key.Action),
        };
        if (command is not null)
        {
            _vm.RunCommand(command);
        }
    }

    public void Dispose()
    {
        _input?.Dispose();
        _input = null;
    }
}
