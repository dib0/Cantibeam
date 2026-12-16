using Cantibeam.Core.Settings;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.App.ViewModels;

/// <summary>One note or controller in Options > MIDI and the action it runs.</summary>
public sealed partial class MidiRow : ObservableObject
{
    public MidiRow(MidiTrigger? trigger, StreamDeckKey key)
    {
        Trigger = trigger?.ToString() ?? string.Empty;
        Key = new StreamDeckKeyRow(0, key);
    }

    /// <summary>"note 60" or "cc 64".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsValid))]
    public partial string Trigger { get; set; }

    /// <summary>The action, with the section, item or message it needs.</summary>
    public StreamDeckKeyRow Key { get; }

    public bool IsValid => MidiTrigger.Parse(Trigger) is not null;

    /// <summary>The mapping to store, or null when the note or the action is not set.</summary>
    public MidiMapping? ToMapping() =>
        MidiTrigger.Parse(Trigger) is { } trigger && Key.ToKey() is { } key && key != StreamDeckKey.None ? new MidiMapping(trigger, key) : null;
}
