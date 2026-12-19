using Cantibeam.Core.Schedules;
using Cantibeam.Core.Settings;

namespace Cantibeam.Tests;

public class SignalTests
{
    [Theory]
    [InlineData("note 60", 0x90, 60, 127, true)]
    [InlineData("note 60 100 2", 0x91, 60, 100, true)]
    [InlineData("CC  20 5", 0xB0, 20, 5, false)]
    [InlineData("program 5 16", 0xCF, 5, 0, false)]
    public void Midi_targets_are_read(string target, int status, int data1, int data2, bool isNote) =>
        Assert.Equal(new MidiSignal((byte)status, (byte)data1, (byte)data2, isNote), Signal.Create("x", SignalKind.Midi, target)!.AsMidi());

    [Theory]
    [InlineData(SignalKind.Midi, "note")]
    [InlineData(SignalKind.Midi, "note 128")]
    [InlineData(SignalKind.Midi, "note 1 1 17")]
    [InlineData(SignalKind.Midi, "note 1 1 1 1")]
    [InlineData(SignalKind.Midi, "program 1 1 1")]
    [InlineData(SignalKind.Midi, "bang 1")]
    [InlineData(SignalKind.Osc, "host:8000")]
    [InlineData(SignalKind.Osc, "host /cue")]
    [InlineData(SignalKind.Osc, ":8000 /cue")]
    [InlineData(SignalKind.Osc, "host:8000 cue")]
    [InlineData(SignalKind.Osc, "host:70000 /cue")]
    [InlineData(SignalKind.Http, "")]
    [InlineData(SignalKind.Http, "GET")]
    [InlineData(SignalKind.Http, "file:///etc/passwd")]
    [InlineData(SignalKind.Http, "http://x/ body without a method")]
    public void Targets_that_cannot_be_read_make_no_signal(SignalKind kind, string target) => Assert.Null(Signal.Create("x", kind, target));

    [Fact]
    public void Osc_messages_are_written_as_the_protocol_asks()
    {
        var osc = Signal.Create("x", SignalKind.Osc, "10.0.0.5:8000 /cue/1 1 0.5 \"two words\" \"3\"")!.AsOsc()!;
        Assert.Equal(("10.0.0.5", 8000, "/cue/1"), (osc.Host, osc.Port, osc.Address));
        Assert.Equal([1, 0.5f, "two words", "3"], osc.Arguments);
        var bytes = osc.ToBytes();
        byte[] expected = [.. "/cue/1\0\0,ifss\0\0\0"u8, 0, 0, 0, 1, 0x3F, 0, 0, 0, .. "two words\0\0\0"u8, .. "3\0\0\0"u8];
        Assert.Equal(expected, bytes);
    }

    [Fact]
    public void Web_requests_are_read()
    {
        Assert.Equal(new HttpSignal("GET", new Uri("http://x/a"), null), Signal.Create("x", SignalKind.Http, "http://x/a")!.AsHttp());
        Assert.Equal(new HttpSignal("POST", new Uri("https://x/a"), "{ \"a\": 1 }"), Signal.Create("x", SignalKind.Http, "post https://x/a { \"a\": 1 }")!.AsHttp());
        Assert.Equal(string.Empty, Signal.Create("x", SignalKind.Http, "PUT http://x/a")!.AsHttp()!.Body);
    }

    [Fact]
    public void Signals_are_stored_and_found_by_name()
    {
        var signal = Signal.Create(" a=b ", SignalKind.Http, "http://x/?q=1:2")!;
        Assert.Equal("http:a-b=http://x/?q=1:2", signal.ToString());
        Assert.Equal(signal, Signal.Parse(signal.ToString()));
        Assert.Equal(signal, Signal.Find(["junk", "0:x=note 1", signal.ToString()], "A-B "));
        Assert.Null(Signal.Find([signal.ToString()], "other"));
        Assert.Null(Signal.Parse(null));
        Assert.Null(Signal.Parse("midi:=note 1"));
        Assert.Equal(Signal.MaxNameLength, Signal.Create(new string('n', 200), SignalKind.Midi, "note 1")!.Name.Length);
    }

    [Fact]
    public void Item_actions_and_going_on_are_kept_in_the_schedule_file_but_nothing_that_changes_the_screen()
    {
        var item = new VideoItem("film.mp4")
        {
            ContinueWhenDone = true,
            Actions = [StreamDeckKey.Parse("signal:Lights"), StreamDeckKey.Parse("stopwatch-restart"), StreamDeckKey.Parse("next-item"), StreamDeckKey.Parse("clear")],
        };
        var stored = ScheduleItemTypes.Save(item, f => f);
        var loaded = ScheduleItemTypes.Load(stored, f => f)!;
        Assert.True(loaded.ContinueWhenDone);
        Assert.Equal(["signal:Lights", "stopwatch-restart"], loaded.Actions.Select(a => a.ToString()));

        var plain = ScheduleItemTypes.Save(new TextItem("a", "b"), f => f);
        Assert.False(plain.ContainsKey("actions"));
        Assert.False(plain.ContainsKey("continue"));
    }

    [Fact]
    public void Only_items_that_end_can_go_on()
    {
        Assert.True(new VideoItem("a.mp4").CanEnd);
        Assert.True(new AudioItem("a.mp3").CanEnd);
        Assert.False(new TextItem("a", "b").CanEnd);
        Assert.True(new TextItem("a", "b") { AdvanceSeconds = 5 }.CanEnd);
        Assert.False(new TextItem("a", "b") { AdvanceSeconds = 5, Loop = true }.CanEnd);
    }
}
