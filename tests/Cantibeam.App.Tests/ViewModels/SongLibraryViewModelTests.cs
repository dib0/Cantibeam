using Cantibeam.App.ViewModels;

namespace Cantibeam.App.Tests.ViewModels;

public sealed class SongLibraryViewModelTests
{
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
