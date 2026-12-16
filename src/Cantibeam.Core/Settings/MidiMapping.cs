using System.Globalization;

namespace Cantibeam.Core.Settings;

/// <summary>What on a MIDI device starts an action: a note (a pad or key) or a controller (a button or pedal).</summary>
public enum MidiKind
{
    Note,
    Control,
}

/// <summary>One note or controller number, 0 to 127.</summary>
public sealed record MidiTrigger(MidiKind Kind, int Number)
{
    /// <summary>"note 60" or "cc 64", as stored and shown.</summary>
    public override string ToString() => (Kind == MidiKind.Note ? "note " : "cc ") + Number.ToString(CultureInfo.InvariantCulture);

    /// <summary>"note 60", "cc 64" (also "control 64"), case and spaces ignored; null for anything else.</summary>
    public static MidiTrigger? Parse(string? text)
    {
        var parts = (text ?? string.Empty).Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number is < 0 or > 127)
        {
            return null;
        }

        return parts[0] switch
        {
            "note" => new MidiTrigger(MidiKind.Note, number),
            "cc" or "control" => new MidiTrigger(MidiKind.Control, number),
            _ => null,
        };
    }
}

/// <summary>A note or controller with the action it runs, the same actions a Stream Deck key has.</summary>
public sealed record MidiMapping(MidiTrigger Trigger, StreamDeckKey Key)
{
    /// <summary>As stored in the settings: "note 60=next", "cc 20=section:C".</summary>
    public override string ToString() => $"{Trigger}={Key}";

    /// <summary>A stored mapping; null when the trigger is not valid or the action is none or unknown.</summary>
    public static MidiMapping? Parse(string? stored)
    {
        var equals = stored?.IndexOf('=', StringComparison.Ordinal) ?? -1;
        if (equals < 0 || MidiTrigger.Parse(stored![..equals]) is not { } trigger)
        {
            return null;
        }

        var key = StreamDeckKey.Parse(stored[(equals + 1)..]);
        return key == StreamDeckKey.None ? null : new MidiMapping(trigger, key);
    }
}

/// <summary>
/// Turns MIDI messages into presses: a note going down (note on with a velocity), or a controller going from below
/// 64 to 64 or more, so a button press counts once and a fader counts once each time it passes the middle.
/// </summary>
public sealed class MidiPresses
{
    private readonly int[] _controls = new int[128];

    /// <summary>The trigger a three-byte message presses, or null (note off, controller release, clock and the rest).</summary>
    public MidiTrigger? Pressed(int status, int data1, int data2)
    {
        if (data1 is < 0 or > 127)
        {
            return null;
        }

        switch (status & 0xF0)
        {
            case 0x90 when data2 > 0:
                return new MidiTrigger(MidiKind.Note, data1);
            case 0xB0:
                var before = _controls[data1];
                _controls[data1] = data2;
                return data2 >= 64 && before < 64 ? new MidiTrigger(MidiKind.Control, data1) : null;
            default:
                return null;
        }
    }
}
