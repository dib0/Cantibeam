using Cantibeam.App.ViewModels;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Settings;
using Cantibeam.Core.Songs;

namespace Cantibeam.App.Tests.ViewModels;

/// <summary>Library > Suggest songs for a theme.</summary>
public sealed class SongSuggestionsViewModelTests
{
    [Fact]
    public Task Songs_of_the_library_are_suggested_for_a_theme_and_added_to_the_schedule() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        await h.Data.AddSongAsync("Amazing Grace", "Verse 1\nAmazing grace, how sweet the sound", author: "John Newton");
        await h.Data.AddSongAsync("Joy to the World", "Verse 1\nJoy to the world, the Lord is come");
        var all = await h.Data.Services.Songs.GetAllAsync(TestContext.Current.CancellationToken);
        var grace = all.ToList().FindIndex(s => s.Title == "Amazing Grace") + 1;

        using var server = new FakeAiServer(
            FakeAiServer.OpenAiText($$"""{"songs":[{"id":{{grace}},"score":9,"reason":"Zingt over genade."},{"id":99,"score":10,"reason":"Not in the library."}]}"""),
            FakeAiServer.OpenAiText("""{"songs":[]}"""),
            FakeAiServer.OpenAiText("no JSON"));
        var added = new List<Song>();
        var vm = new SongSuggestionsViewModel(h.Data.Services.Songs, new AiConfig(AiProvider.Custom, null, "test", server.OpenAiBase), added.Add);
        Assert.False(vm.SuggestCommand.CanExecute(null));
        vm.Theme = "Grace";
        vm.Extra = "for children";
        Assert.True(vm.SuggestCommand.CanExecute(null));

        var window = new Cantibeam.App.Views.SongSuggestionsWindow { DataContext = vm };
        window.Show();
        try
        {
            await vm.SuggestCommand.ExecuteAsync(null);
            var suggestion = Assert.Single(vm.Suggestions);
            Assert.Equal(("Amazing Grace", "John Newton", "Zingt over genade.", true, true, false), (suggestion.Title, suggestion.Detail, suggestion.Reason, suggestion.HasDetail, suggestion.HasReason, suggestion.IsAdded));
            Assert.Equal("Amazing Grace", suggestion.ToString());
            Assert.Equal(("Songs suggested: 1", true), (vm.Status, vm.HasSuggestions));
            Assert.Contains("Theme: Grace", server.Requests[0].Body, StringComparison.Ordinal);
            Assert.Contains("for children", server.Requests[0].Body, StringComparison.Ordinal);
            Assert.Contains("Amazing grace, how sweet the sound", server.Requests[0].Body, StringComparison.Ordinal);
            UI.Pump();

            vm.AddCommand.Execute(suggestion);
            vm.AddCommand.Execute(null);
            Assert.Equal("Amazing Grace", Assert.Single(added).Title);
            Assert.Equal((true, "Added to the schedule: Amazing Grace"), (suggestion.IsAdded, vm.Status));

            // Nothing fits, and then the service gives no usable answer: the window says so.
            await vm.SuggestCommand.ExecuteAsync(null);
            Assert.Equal(("No songs in the library fit this theme.", false), (vm.Status, vm.HasSuggestions));
            await vm.SuggestCommand.ExecuteAsync(null);
            Assert.False(vm.HasSuggestions);
            Assert.NotEqual(string.Empty, vm.Status);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task An_empty_library_is_not_sent_and_the_menu_needs_an_AI_service() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var ai = new AiConfig(AiProvider.Custom, null, "test", new Uri("http://127.0.0.1:9/v1"));
        var vm = new SongSuggestionsViewModel(h.Data.Services.Songs, ai, _ => { }) { Theme = "Hope" };
        await vm.SuggestCommand.ExecuteAsync(null);
        Assert.Equal("The library has no songs yet.", vm.Status);

        // Without an AI service in the options the menu says where to set one up.
        await h.Vm.SuggestSongsCommand.ExecuteAsync(null);
        Assert.Empty(h.Dialogs.SongSuggestionsShown);

        h.Data.Services.Settings.AiProvider = AiProvider.Custom;
        h.Data.Services.Settings.AiModel = "test";
        h.Data.Services.Settings.AiBaseUrl = "http://127.0.0.1:9/v1";
        await h.Vm.SuggestSongsCommand.ExecuteAsync(null);
        var shown = Assert.Single(h.Dialogs.SongSuggestionsShown);
        shown.Add(new Song { Title = "Amazing Grace", Lyrics = "Amazing grace" });
        Assert.Equal("Amazing Grace", Assert.IsType<SongItem>(Assert.Single(h.Vm.ScheduleItems)).Title);
    });
}
