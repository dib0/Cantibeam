using Cantibeam.App.ViewModels;
using Cantibeam.Core.Songs;

namespace Cantibeam.App.Tests.ViewModels;

public sealed class SongSheetViewModelTests
{
    private static readonly Song WithChords = new() { Title = "Grace", Key = " G ", Lyrics = "Verse 1\nG       C\nAmazing grace" };
    private static readonly Song Plain = new() { Title = "Plain", Lyrics = "Verse 1\nWords only" };

    [Fact]
    public void One_song_with_chords_can_be_transposed()
    {
        var vm = new SongSheetViewModel([WithChords]);
        Assert.Equal("Grace", vm.Heading);
        Assert.True(vm.HasChords);
        Assert.True(vm.IncludeChords);
        Assert.True(vm.CanTranspose);
        Assert.Equal("Key: G", vm.KeyText);

        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        vm.Transpose = 2;
        Assert.Contains(nameof(SongSheetViewModel.KeyText), changed);
        Assert.Equal("Key: G → A", vm.KeyText);
        Assert.Equal(2, vm.Semitones);

        vm.Transpose = 40;
        Assert.Equal(11, vm.Semitones);
        vm.Transpose = null;
        Assert.Equal(0, vm.Semitones);

        vm.Transpose = 2;
        var sheet = Assert.Single(vm.BuildSheets());
        Assert.True(sheet.HasChords);
        Assert.Contains("A", string.Join("\n", sheet.Sections.SelectMany(s => s.Lines).Select(l => l.Chords)), StringComparison.Ordinal);
    }

    [Fact]
    public void Several_songs_are_never_transposed()
    {
        var vm = new SongSheetViewModel([WithChords, Plain]);
        Assert.Equal("2 songs", vm.Heading);
        Assert.False(vm.CanTranspose);
        Assert.Equal(string.Empty, vm.KeyText);
        vm.Transpose = 3;
        vm.IncludeChords = false;
        Assert.Equal(2, vm.BuildSheets().Count);
    }

    [Fact]
    public void A_song_without_chords_or_key()
    {
        var vm = new SongSheetViewModel([Plain]);
        Assert.False(vm.HasChords);
        Assert.False(vm.IncludeChords);
        Assert.False(vm.CanTranspose);
        Assert.Equal(string.Empty, vm.KeyText);
    }
}
