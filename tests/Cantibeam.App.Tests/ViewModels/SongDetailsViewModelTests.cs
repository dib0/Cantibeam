using Avalonia.Input.Platform;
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

        var canSave = false;
        vm.SaveCommand.CanExecuteChanged += (_, _) => canSave = vm.SaveCommand.CanExecute(null);
        await vm.AskCommand.ExecuteAsync(null);
        Assert.True(canSave); // The button heard that the questions are over.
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
        Assert.Equal("Other", vm.LookUpTitle);
        vm.StopLookUpCommand.Execute(null);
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
    public Task Numbers_are_taken_from_copied_SongSelect_addresses_one_song_after_the_other() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var songs = new List<Song>();
        foreach (var (title, words) in new[] { ("Alpha", "First words about the morning"), ("Beta", "Completely other lines tonight"), ("Gamma", "Nothing like those before here") })
        {
            songs.Add(await h.Data.AddSongAsync(title, "Verse 1\n" + words));
        }

        var opened = new List<string>();
        h.Dialogs.OpenWebPage = address =>
        {
            opened.Add(Uri.UnescapeDataString(address.Query));
            return Task.CompletedTask;
        };
        var vm = new SongDetailsViewModel(h.Data.Services.Songs, h.Dialogs, null);
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Equal("Look up CCLI numbers on SongSelect (songs: 3)", vm.LookUpText);
        var window = new Cantibeam.App.Views.SongDetailsWindow { DataContext = vm };
        window.Show();
        try
        {
            // An address from before is not for this song.
            await window.Clipboard!.SetTextAsync("https://songselect.ccli.com/songs/99999/before");
            await vm.LookUpCommand.ExecuteAsync(null);
            UI.Pump();
            await window.ReadClipboardAsync();
            Assert.Equal(("Alpha", 0), (vm.LookUpTitle, vm.Suggestions.Count));

            // Something else that is copied stays on the clipboard.
            await window.Clipboard!.SetTextAsync("shopping list");
            await window.ReadClipboardAsync();
            Assert.Equal("shopping list", await window.Clipboard!.TryGetTextAsync());

            await window.Clipboard!.SetTextAsync("https://songselect.ccli.com/songs/11111/alpha");
            await window.ReadClipboardAsync();
            await window.ReadClipboardAsync(); // Used once.
            Assert.Equal("Beta", vm.LookUpTitle);
            var taken = Assert.Single(vm.Suggestions);
            Assert.Equal(("11111", true, "SongSelect"), (taken.Value, taken.IsChosen, taken.Source));

            await vm.SkipLookUpCommand.ExecuteAsync(null);
            await vm.TakeNumberAsync("33333");
            Assert.False(vm.IsLookingUp);
            Assert.Equal(["?search=Alpha", "?search=Beta", "?search=Gamma"], opened);
            Assert.Equal("Look up CCLI numbers on SongSelect (songs: 1)", vm.LookUpText); // The skipped one.

            await vm.SaveCommand.ExecuteAsync(null);
            Assert.Equal("33333", (await h.Data.Services.Songs.GetAsync(songs[2].Id, TestContext.Current.CancellationToken))!.Ccli);

            // Without a browser it stops.
            h.Dialogs.OpenWebPage = _ => throw new InvalidOperationException("No browser");
            await vm.LookUpCommand.ExecuteAsync(null);
            Assert.False(vm.IsLookingUp);
            Assert.Equal("No browser", h.Dialogs.Messages[^1].Message);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task A_value_that_was_not_wanted_is_not_ticked_again_after_saving() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        await h.Data.AddSongAsync("Grace", author: "Wrong");
        await h.Data.AddSongAsync("Grace (copy)");
        var other = await h.Data.AddSongAsync("Other", "Verse 1\nSomething else entirely for once");
        var vm = new SongDetailsViewModel(h.Data.Services.Songs, h.Dialogs, null);
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Single(vm.Suggestions).IsChosen = false;
        h.Dialogs.OpenWebPage = _ => Task.CompletedTask;
        await vm.LookUpCommand.ExecuteAsync(null);
        while (vm.LookedUp?.Id != other.Id)
        {
            await vm.SkipLookUpCommand.ExecuteAsync(null);
        }

        await vm.TakeNumberAsync("33333");
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(("Wrong", false), (Assert.Single(vm.Suggestions).Value, vm.Suggestions[0].IsChosen));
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
