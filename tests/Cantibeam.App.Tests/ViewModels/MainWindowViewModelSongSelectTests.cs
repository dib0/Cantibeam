using Cantibeam.App.ViewModels;

namespace Cantibeam.App.Tests.ViewModels;

/// <summary>Searching CCLI SongSelect in the browser for what is typed in the song search.</summary>
public sealed class MainWindowViewModelSongSelectTests
{
    [Fact]
    public void The_search_address_carries_the_typed_words()
    {
        Assert.Equal("https://songselect.ccli.com/", MainWindowViewModel.SongSelectSearch("  ").AbsoluteUri);
        Assert.Equal("https://songselect.ccli.com/", MainWindowViewModel.SongSelectSearch(null).AbsoluteUri);
        Assert.Equal("https://songselect.ccli.com/search/results?search=Amazing%20grace%20%26%20more", MainWindowViewModel.SongSelectSearch(" Amazing grace & more ").AbsoluteUri);
    }

    [Fact]
    public Task The_browser_opens_SongSelect_and_the_user_is_told_how_to_import() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var opened = new List<Uri>();
        h.Dialogs.OpenWebPage = address =>
        {
            opened.Add(address);
            return Task.CompletedTask;
        };
        h.Vm.Library.SearchText = "Psalm 23";
        await h.Vm.SearchSongSelectCommand.ExecuteAsync(null);
        Assert.Equal("https://songselect.ccli.com/search/results?search=Psalm%2023", opened.Single().AbsoluteUri);
        Assert.StartsWith("Download the song from SongSelect", h.Vm.StatusText, StringComparison.Ordinal);

        h.Dialogs.OpenWebPage = _ => throw new InvalidOperationException("No browser");
        await h.Vm.SearchSongSelectCommand.ExecuteAsync(null);
        Assert.Equal(("Search on SongSelect", "No browser"), (h.Dialogs.Messages[^1].Title, h.Dialogs.Messages[^1].Message));
    });
}
