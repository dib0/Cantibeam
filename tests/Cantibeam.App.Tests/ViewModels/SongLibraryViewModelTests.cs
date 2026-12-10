using Cantibeam.App.ViewModels;

namespace Cantibeam.App.Tests.ViewModels;

public sealed class SongLibraryViewModelTests
{
    [Fact]
    public Task The_selected_song_is_previewed_below_the_list() => UI.Run(async () =>
    {
        using var data = await TestData.CreateAsync();
        var song = await data.AddSongAsync("Amazing Grace", string.Join('\n', "Verse 1", "G  C", "Amazing grace", "", "Chorus", "My chains are gone"), "John Newton");
        song.Ccli = "22025";
        song.Key = "G";
        song.Translations["Nederlands"] = "Couplet 1\nGenade";
        await data.Services.Songs.SaveAsync(song, TestContext.Current.CancellationToken);
        using var vm = new SongLibraryViewModel(data.Services.Songs);
        await vm.RefreshAsync();
        Assert.False(vm.HasPreview);

        vm.SelectedSong = vm.Results[0];
        await vm.PreviewLoading;
        Assert.True(vm.HasPreview);
        Assert.Equal("Amazing Grace", vm.Preview!.Title);
        Assert.Equal("John Newton · CCLI 22025 · Key G · Translations: Nederlands", vm.Preview.Details);
        Assert.Equal(["Verse 1", "Chorus"], vm.Preview.Sections.Select(s => s.Title));
        Assert.Equal("Amazing grace", vm.Preview.Sections[0].Text);

        vm.SelectedSong = null;
        await vm.PreviewLoading;
        Assert.False(vm.HasPreview);
    });

    [Fact]
    public Task Searching_lists_matches_and_selects_the_first() => UI.Run(async () =>
    {
        using var data = await TestData.CreateAsync();
        using var vm = new SongLibraryViewModel(data.Services.Songs);
        await vm.RefreshAsync();
        Assert.True(vm.IsLibraryEmpty);
        Assert.Equal("0 songs", vm.ResultSummary);

        await data.AddSongAsync("Amazing Grace");
        await UI.WaitFor(() => vm.Results.Count == 1, what: "the library follows a saved song");
        Assert.Equal("1 song", vm.ResultSummary);
        Assert.False(vm.IsLibraryEmpty);
        Assert.Null(vm.SelectedSong);

        await data.AddSongAsync("Grace Alone");
        await UI.WaitFor(() => vm.Results.Count == 2);
        Assert.Equal("2 songs", vm.ResultSummary);

        vm.SearchText = "alone";
        await UI.WaitFor(() => vm.Results.Count == 1, what: "the debounced search");
        Assert.Equal("1 match", vm.ResultSummary);
        Assert.Equal("Grace Alone", vm.SelectedSong?.Title);

        vm.SearchText = "grace";
        await UI.WaitFor(() => vm.Results.Count == 2);
        Assert.Equal("2 matches", vm.ResultSummary);

        // The selection is kept when it is still among the results.
        Assert.Equal("Grace Alone", vm.SelectedSong?.Title);

        // Typing quickly runs only the last search.
        vm.SearchText = "a";
        vm.SearchText = "amazing";
        await UI.WaitFor(() => vm.Results.Count == 1);
        Assert.Equal("Amazing Grace", vm.SelectedSong?.Title);
    });
}
