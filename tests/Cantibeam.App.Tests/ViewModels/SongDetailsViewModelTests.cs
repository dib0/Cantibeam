using Cantibeam.App.ViewModels;
using Cantibeam.Core.Settings;
using Cantibeam.Core.Songs;

namespace Cantibeam.App.Tests.ViewModels;

/// <summary>Library > Complete song details.</summary>
public sealed class SongDetailsViewModelTests
{
    [Fact]
    public Task Details_come_from_copies_and_the_AI_service_and_are_saved_when_ticked() => UI.Run(async () =>
    {
        var ct = TestContext.Current.CancellationToken;
        using var h = await MainHarness.CreateAsync();
        var songs = h.Data.Services.Songs;
        await h.Data.AddSongAsync("Grace", author: "John Newton");
        var copy = await h.Data.AddSongAsync("Grace (copy)");
        var other = await h.Data.AddSongAsync("Other", "Verse 1\nSomething else entirely for once");

        using var server = new FakeAiServer(
            FakeAiServer.OpenAiText("""{"songs":[{"id":1,"ccli":"22025"},{"id":3,"author":"Someone","ccli":"1234567"}]}"""),
            FakeAiServer.OpenAiText("no JSON"));
        var vm = new SongDetailsViewModel(songs, h.Dialogs, new AiConfig(AiProvider.Custom, null, "test", server.OpenAiBase));
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Equal("Author (2)", vm.Choices[0].Label);
        var fromCopy = Assert.Single(vm.Suggestions);
        Assert.Equal(("Grace (copy)", "John Newton", true, "Another copy in the library"), (fromCopy.Title, fromCopy.Value, fromCopy.IsChosen, fromCopy.Source));
        Assert.Equal("Ask the AI service (songs: 3)", vm.AskText);

        await vm.AskCommand.ExecuteAsync(null);
        Assert.Equal("Asked about 3 of 3 songs. Details found: 4", vm.Status);
        Assert.False(vm.AskCommand.CanExecute(null)); // Asked once; asking again gives the same.
        Assert.All(vm.Suggestions.Where(s => s.Detail == SongDetail.Ccli), s => Assert.False(s.IsChosen)); // To be checked first.

        // A number checked on SongSelect, and corrected there.
        var number = vm.Suggestions.Single(s => s.Song.Id == other.Id && s.Detail == SongDetail.Ccli);
        Uri? opened = null;
        h.Dialogs.OpenWebPage = address =>
        {
            opened = address;
            return Task.CompletedTask;
        };
        await vm.CheckCommand.ExecuteAsync(number);
        Assert.Equal("songselect.ccli.com", opened?.Host);
        number.IsChosen = true;
        number.Value = "12x";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal("This cannot be right: Other, CCLI number: 12x", vm.Status);
        number.Value = "7654321";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Songs completed: 2", vm.Status);
        Assert.Equal("John Newton", (await songs.GetAsync(copy.Id, ct))!.Author);
        var saved = (await songs.GetAsync(other.Id, ct))!;
        Assert.Equal(("Someone", "7654321"), (saved.Author, saved.Ccli));
        Assert.Equal((SongDetail.Ccli, false), (Assert.Single(vm.Suggestions).Detail, vm.Suggestions[0].IsChosen)); // Left for another look.

        // Something else is looked for too, and the service answers badly: what was found stays.
        vm.Choices[3].IsChosen = true;
        Assert.True(vm.AskCommand.CanExecute(null));
        await vm.AskCommand.ExecuteAsync(null);
        Assert.StartsWith("The AI service's answer could not be read. Asked about 0 of 3 songs.", vm.Status, StringComparison.Ordinal);
        Assert.Single(vm.Suggestions);
        vm.ChooseAllCommand.Execute(null);
        Assert.True(vm.SaveCommand.CanExecute(null));
        vm.ChooseNoneCommand.Execute(null);
        Assert.False(vm.SaveCommand.CanExecute(null));
    });

    [Fact]
    public Task Without_an_AI_service_only_the_library_is_used() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        await h.Data.AddSongAsync("Grace");
        var vm = new SongDetailsViewModel(h.Data.Services.Songs, h.Dialogs, null);
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.False(vm.HasAi || vm.HasSuggestions || vm.AskCommand.CanExecute(null));

        await h.Vm.ShowSongDetailsCommand.ExecuteAsync(null);
        Assert.Equal(1, h.Dialogs.SongDetailsShown);
    });
}
