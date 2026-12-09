using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;

namespace Cantibeam.App.Tests.ViewModels;

public class SectionJumpViewModelTests
{
    private const string Lyrics = "Verse 1\nOne a\nOne b\n\nChorus\nRefrain words\n\nVerse 2\nTwo a\n\nBridge\nBridge words";

    [Fact]
    public Task Typed_section_keys_move_the_live_song() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        var t = DateTimeOffset.Now;
        Assert.False(vm.TypeSectionKey('C', t)); // nothing live

        vm.InsertItem(new SongItem(new Song { Title = "Song", Lyrics = Lyrics }), 0);
        vm.InsertItem(new TextItem("Note", "Verse 1\nnot a song"), 1);
        vm.SelectedScheduleItem = vm.ScheduleItems[0];
        vm.GoLiveCommand.Execute(null);
        Assert.Equal(["V1", "C", "V2", "B"], vm.Live.SectionKeys);
        Assert.True(vm.Live.HasSectionKeys);

        Assert.True(vm.TypeSectionKey('c', t));
        Assert.Equal("Chorus", vm.Live.CurrentSlide!.Label);
        Assert.True(vm.TypeSectionKey('B', t));
        Assert.Equal("Bridge", vm.Live.CurrentSlide!.Label);
        Assert.True(vm.TypeSectionKey('V', t));            // the next verse, going round
        Assert.Equal("Verse 1", vm.Live.CurrentSlide!.Label);
        Assert.True(vm.TypeSectionKey('2', t.AddSeconds(1))); // V then 2
        Assert.Equal("Verse 2", vm.Live.CurrentSlide!.Label);
        Assert.False(vm.TypeSectionKey('1', t.AddSeconds(5))); // too late: the digit is not used
        Assert.False(vm.TypeSectionKey('-', t));

        vm.TypeSectionKey('E', t);
        Assert.Equal("This song has no section E.", vm.StatusText);
        Assert.Equal("Verse 2", vm.Live.CurrentSlide!.Label);

        vm.JumpToSectionCommand.Execute("C");
        Assert.Equal("Chorus", vm.Live.CurrentSlide!.Label);
        vm.JumpToSectionCommand.Execute(null);
        Assert.Equal("Chorus", vm.Live.CurrentSlide!.Label);

        // Other items have no section keys.
        vm.SelectedScheduleItem = vm.ScheduleItems[1];
        vm.GoLiveCommand.Execute(null);
        Assert.Empty(vm.Live.SectionKeys);
        Assert.False(vm.TypeSectionKey('V', t));
    });
}
