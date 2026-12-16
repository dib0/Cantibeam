using Avalonia.Threading;
using Cantibeam.App.Services.Midi;
using Cantibeam.App.Tests.ViewModels;
using Cantibeam.App.ViewModels;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Settings;

namespace Cantibeam.App.Tests.Services;

public sealed class MidiControllerTests
{
    [Fact]
    public Task Notes_on_the_MIDI_device_run_their_actions() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        vm.InsertItem(new SongItem(new Core.Songs.Song { Title = "Psalm 42", Lyrics = "Verse 1\nOne\n\nChorus\nRefrain" }), 0);
        vm.InsertItem(new TextItem("Notices", "Coffee"), 1);
        var midi = h.Composition.Get<MidiController>();

        midi.Apply(); // MIDI is off
        Assert.False(midi.IsConnected);
        Assert.Equal(string.Empty, vm.MidiStatus);

        h.Settings.MidiEnabled = true;
        h.Settings.MidiMappings = ["note 36=item:1", "note 38=section:C", "cc 64=black", "note 40=message:Two minutes", "broken", "note 41=next", "note 41=next-item"];
        midi.Apply();
        Assert.True(midi.IsConnected);
        Assert.Equal("MIDI: Pad", vm.MidiStatus);

        var heard = new List<MidiTrigger>();
        void Hear(MidiTrigger t) => heard.Add(t);
        MidiController.Received += Hear;
        try
        {
            h.Midi.Send!(0x90, 36, 100);
            h.Midi.Send!(0x90, 38, 100);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Psalm 42", vm.Live.Item?.Title);
            Assert.Equal("Chorus", vm.Live.CurrentSlide?.Label);
            h.Midi.Send!(0xB0, 64, 127);
            h.Midi.Send!(0xB0, 64, 127);
            Dispatcher.UIThread.RunJobs();
            Assert.True(vm.LiveControl.IsBlack); // pressed once, not twice
            h.Midi.Send!(0x90, 40, 90);
            h.Midi.Send!(0x90, 41, 90); // the last row for a note wins
            h.Midi.Send!(0x90, 99, 90); // not mapped: only heard
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Two minutes", vm.Stage.Message);
            Assert.Equal("Notices", vm.Live.Item?.Title);
            Assert.Equal(new MidiTrigger(MidiKind.Note, 99), heard[^1]);
        }
        finally
        {
            MidiController.Received -= Hear;
        }

        h.Settings.MidiDevice = "Keyboard";
        midi.Apply();
        Assert.Equal("MIDI: not found", vm.MidiStatus);
        Assert.Null(h.Midi.Send);
        midi.Dispose();
    });

    [Fact]
    public Task Options_lists_the_notes_and_adds_the_one_pressed_last() => UI.Run(() =>
    {
        var settings = new AppSettings { MidiEnabled = true, MidiDevice = "Old pad", MidiMappings = ["note 36=next", "cc 64=section:C", "bad"] };
        var vm = new OptionsViewModel(settings, [], [], []) { MidiDeviceNames = ["Pad", "Keyboard"] };
        Assert.Equal(["The first MIDI device found", "Pad", "Keyboard", "Old pad"], vm.MidiDevices.Select(d => d.Label));
        Assert.Equal("Old pad", vm.MidiDevice!.Device);
        Assert.Equal(["Pad", "Keyboard", "Old pad"], vm.MidiDeviceNames);
        Assert.Equal(["note 36", "cc 64"], vm.MidiRows.Select(r => r.Trigger));
        Assert.Equal("C", vm.MidiRows[1].Key.Argument);
        Assert.StartsWith("Press a pad", vm.LastMidiText, StringComparison.Ordinal);
        Assert.False(vm.AddLastMidiCommand.CanExecute(null));

        vm.Heard(new MidiTrigger(MidiKind.Note, 36));
        vm.AddLastMidiCommand.Execute(null); // already there
        Assert.Equal(2, vm.MidiRows.Count);
        vm.Heard(new MidiTrigger(MidiKind.Note, 48));
        Assert.Equal("Last pressed: note 48", vm.LastMidiText);
        vm.AddLastMidiCommand.Execute(null);
        vm.AddMidiRowCommand.Execute(null);
        vm.MidiRows[^1].Trigger = "nonsense";
        Assert.False(vm.MidiRows[^1].IsValid);
        vm.RemoveMidiRowCommand.Execute(vm.MidiRows[0]);
        vm.RemoveMidiRowCommand.Execute(null);
        vm.MidiDevice = vm.MidiDevices[0];
        vm.MidiEnabled = false;
        vm.Apply();
        Assert.Equal(["cc 64=section:C", "note 48=next"], settings.MidiMappings);
        Assert.Null(settings.MidiDevice);
        Assert.False(settings.MidiEnabled);
    });

    [Fact]
    public void The_system_inputs_can_be_listed()
    {
        var inputs = new WinMmMidiInputs();
        Assert.NotNull(inputs.Names());
        Assert.Null(inputs.Open("No such MIDI device", (_, _, _) => { }));
    }
}
