using Cantibeam.Core.Settings;

namespace Cantibeam.Tests;

public sealed class MidiMappingTests
{
    [Fact]
    public void Notes_and_controllers_are_written_and_read_back()
    {
        Assert.Equal(new MidiTrigger(MidiKind.Note, 60), MidiTrigger.Parse(" Note  60 "));
        Assert.Equal(new MidiTrigger(MidiKind.Control, 64), MidiTrigger.Parse("control 64"));
        Assert.Equal("cc 64", MidiTrigger.Parse("CC 64")!.ToString());
        Assert.Null(MidiTrigger.Parse("note 128"));
        Assert.Null(MidiTrigger.Parse("pitch 3"));
        Assert.Null(MidiTrigger.Parse("note"));
        Assert.Null(MidiTrigger.Parse(null));

        var mapping = MidiMapping.Parse("note 36=section:C")!;
        Assert.Equal((new MidiTrigger(MidiKind.Note, 36), "section", "C"), (mapping.Trigger, mapping.Key.Action, mapping.Key.Argument));
        Assert.Equal("note 36=section:C", mapping.ToString());
        Assert.Null(MidiMapping.Parse("note 36=none"));
        Assert.Null(MidiMapping.Parse("note 36=fly"));
        Assert.Null(MidiMapping.Parse("note 36"));
        Assert.Null(MidiMapping.Parse("cc 300=next"));
    }

    [Fact]
    public void A_press_counts_once_for_notes_and_for_controllers_passing_half_way()
    {
        var presses = new MidiPresses();
        Assert.Equal(new MidiTrigger(MidiKind.Note, 60), presses.Pressed(0x90, 60, 100));
        Assert.Equal(new MidiTrigger(MidiKind.Note, 61), presses.Pressed(0x93, 61, 1)); // any channel
        Assert.Null(presses.Pressed(0x90, 60, 0)); // note on without velocity is note off
        Assert.Null(presses.Pressed(0x80, 60, 64)); // note off
        Assert.Equal(new MidiTrigger(MidiKind.Control, 64), presses.Pressed(0xB0, 64, 127));
        Assert.Null(presses.Pressed(0xB0, 64, 127)); // still down
        Assert.Null(presses.Pressed(0xB0, 64, 100));
        Assert.Null(presses.Pressed(0xB0, 64, 0)); // released
        Assert.NotNull(presses.Pressed(0xB0, 64, 70)); // pressed again
        Assert.Null(presses.Pressed(0xF8, 0, 0)); // clock
        Assert.Null(presses.Pressed(0x90, 200, 10));
    }
}
