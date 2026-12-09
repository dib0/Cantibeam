using Cantibeam.Core.Schedules;
using Cantibeam.Core.Settings;

namespace Cantibeam.App.Tests.ViewModels;

/// <summary>The AI commands against a local stand-in for an OpenAI-compatible server.</summary>
public sealed class MainWindowViewModelAiTests
{
    private static void UseServer(MainHarness h, FakeAiServer server)
    {
        h.Settings.AiProvider = AiProvider.Custom;
        h.Settings.AiBaseUrl = server.OpenAiBase.ToString();
        h.Settings.AiModel = "test";
    }

    [Fact]
    public Task Without_an_AI_service_the_user_is_told_where_to_set_one_up() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        await h.Vm.NewSongFromPicturesCommand.ExecuteAsync(null);
        await h.Vm.NewScheduleFromOrderOfServiceCommand.ExecuteAsync(null);
        Assert.Equal(2, h.Dialogs.Messages.Count);
        Assert.All(h.Dialogs.Messages, m => Assert.Equal("No AI service", m.Title));
        Assert.Empty(h.Dialogs.FileRequests);
    });

    [Fact]
    public Task A_song_is_read_from_pictures_and_saved_after_editing() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        using var server = new FakeAiServer(FakeAiServer.OpenAiText("""{"title":"Read song","lyrics":"Verse 1\nFrom the picture"}"""));
        UseServer(h, server);
        var picture = TestFiles.Png(h.Data.File("page.png"));
        h.Dialogs.OpenFilesResults.Enqueue([picture]);
        h.Dialogs.EditSong = song => song;

        await h.Vm.NewSongFromPicturesCommand.ExecuteAsync(null);

        Assert.Equal("Read song", h.Dialogs.EditedSongs.Single().Title);
        Assert.Equal("Saved “Read song”.", h.Vm.StatusText);
        Assert.Equal(["Preparing the pictures...", "Pictures sent to the AI service: 1. Waiting for the answer..."], h.Dialogs.ProgressSteps);
        Assert.Contains("data:image/png;base64,", server.Requests.Single().Body, StringComparison.Ordinal);
        Assert.Contains("*.pdf", h.Dialogs.FileRequests.Single().Filters.Single().Patterns);
    });

    [Fact]
    public Task Reading_a_song_can_fail_be_stopped_or_be_cancelled() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        using var server = new FakeAiServer(FakeAiServer.OpenAiText("""{"error":"This is a shopping list."}"""), FakeAiServer.OpenAiText("""{"lyrics":"Verse 1\nWords"}"""));
        UseServer(h, server);
        var picture = TestFiles.Png(h.Data.File("page.png"));

        // Nothing chosen.
        await h.Vm.NewSongFromPicturesCommand.ExecuteAsync(null);

        // The AI finds no song.
        h.Dialogs.OpenFilesResults.Enqueue([picture]);
        await h.Vm.NewSongFromPicturesCommand.ExecuteAsync(null);
        Assert.Equal("The song could not be read", h.Dialogs.Messages.Single().Title);
        Assert.Contains("shopping list", h.Dialogs.Messages.Single().Message, StringComparison.Ordinal);

        // A file that is not a picture.
        await File.WriteAllTextAsync(h.Data.File("fake.png"), "not a picture", TestContext.Current.CancellationToken);
        h.Dialogs.OpenFilesResults.Enqueue([h.Data.File("fake.png")]);
        await h.Vm.NewSongFromPicturesCommand.ExecuteAsync(null);
        Assert.Equal("The file fake.png could not be read as a picture.", h.Dialogs.Messages[1].Message);

        // Stopped by the user.
        h.Dialogs.StopProgress = true;
        h.Dialogs.OpenFilesResults.Enqueue([picture]);
        await h.Vm.NewSongFromPicturesCommand.ExecuteAsync(null);
        Assert.Empty(h.Dialogs.EditedSongs);
        h.Dialogs.StopProgress = false;

        // Read, but the editor is cancelled: nothing is saved.
        h.Dialogs.OpenFilesResults.Enqueue([picture]);
        await h.Vm.NewSongFromPicturesCommand.ExecuteAsync(null);
        Assert.Single(h.Dialogs.EditedSongs);
        Assert.Equal(0, await h.Data.Services.Songs.CountAsync(TestContext.Current.CancellationToken));
    });

    [Fact]
    public Task A_schedule_is_made_from_an_order_of_service() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var grace = await h.Data.AddSongAsync("Amazing Grace");
        using var server = new FakeAiServer(
            FakeAiServer.OpenAiToolCall("call_1", "search_songs", new { query = "Amazing Grace" }),
            FakeAiServer.OpenAiToolCall("call_2", "get_song", new { id = grace.Id }),
            FakeAiServer.OpenAiToolCall("call_3", "list_bibles", new { }),
            FakeAiServer.OpenAiToolCall("call_4", "list_themes", new { }),
            FakeAiServer.OpenAiToolCall("call_5", "get_bible_passage", new { reference = "John 3:16" }),
            FakeAiServer.OpenAiToolCall("call_6", "unknown_tool", new { }),
            FakeAiServer.OpenAiToolCall("call_7", "create_schedule", new { items = new object[] { new { type = "text", title = "Welcome", text = "Welcome!" }, new { type = "song", songId = grace.Id } } }),
            FakeAiServer.OpenAiText("Added the welcome and Amazing Grace."));
        UseServer(h, server);
        var order = TestFiles.Docx(h.Data.File("order.docx"), "1. Welcome", "2. Amazing Grace");
        h.Dialogs.OpenFileResults.Enqueue(order);

        await h.Vm.NewScheduleFromOrderOfServiceCommand.ExecuteAsync(null);

        Assert.Equal(["Welcome", "Amazing Grace"], h.Vm.ScheduleItems.Select(i => i.Title));
        Assert.Equal("Made a schedule with 2 items. Check it, then save it.", h.Vm.StatusText);
        // The report stays above the schedule while it is checked, instead of a message box that goes away.
        Assert.Empty(h.Dialogs.Messages);
        Assert.Equal("Added the welcome and Amazing Grace.", h.Vm.ScheduleReport);
        Assert.True(h.Vm.HasScheduleReport);
        Assert.EndsWith(" *", h.Vm.WindowTitle, StringComparison.Ordinal);
        Assert.Contains("Asking the AI service...", h.Dialogs.ProgressSteps);
        Assert.Contains("Searching the songs for “Amazing Grace”", h.Dialogs.ProgressSteps);
        Assert.Contains("Listing the Bibles", h.Dialogs.ProgressSteps);
        Assert.Contains("Listing the themes", h.Dialogs.ProgressSteps);
        Assert.Contains("Making the schedule (items: 2)", h.Dialogs.ProgressSteps);
        Assert.Contains(h.Dialogs.ProgressSteps, s => s.StartsWith("Checking song ", StringComparison.Ordinal));
        Assert.Contains(h.Dialogs.ProgressSteps, s => s.StartsWith("Looking up ", StringComparison.Ordinal));

        // Edits keep it; another schedule takes it away.
        h.Vm.InsertItem(new TextItem("Notices", "Coffee"), 2);
        Assert.True(h.Vm.HasScheduleReport);
        h.Dialogs.ConfirmResults.Enqueue(true);
        await h.Vm.NewScheduleCommand.ExecuteAsync(null);
        Assert.Empty(h.Vm.ScheduleItems);
        Assert.Null(h.Vm.ScheduleReport);
    });

    [Fact]
    public Task An_order_of_service_that_gives_no_schedule_or_cannot_be_read() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        using var server = new FakeAiServer(FakeAiServer.OpenAiText(string.Empty), FakeAiServer.OpenAiText("I could not match anything."));
        UseServer(h, server);

        // A text file, answered without a schedule and without a report.
        var text = h.Data.File("order.txt");
        await File.WriteAllTextAsync(text, "Welcome", TestContext.Current.CancellationToken);
        h.Dialogs.OpenFileResults.Enqueue(text);
        await h.Vm.NewScheduleFromOrderOfServiceCommand.ExecuteAsync(null);
        Assert.Equal(("No schedule was made", "The AI service gave no report."), h.Dialogs.Messages[0]);

        // Then with a report.
        h.Dialogs.OpenFileResults.Enqueue(text);
        await h.Vm.NewScheduleFromOrderOfServiceCommand.ExecuteAsync(null);
        Assert.Equal(("No schedule was made", "I could not match anything."), h.Dialogs.Messages[1]);
        Assert.False(h.Vm.HasScheduleReport);
        Assert.Empty(h.Vm.ScheduleItems);

        // An empty file is not sent.
        var empty = h.Data.File("empty.txt");
        await File.WriteAllTextAsync(empty, "  ", TestContext.Current.CancellationToken);
        h.Dialogs.OpenFileResults.Enqueue(empty);
        await h.Vm.NewScheduleFromOrderOfServiceCommand.ExecuteAsync(null);
        Assert.Equal(("The schedule could not be made", "The order of service is empty."), h.Dialogs.Messages[2]);

        // A Word document that is not one.
        var broken = h.Data.File("broken.docx");
        await File.WriteAllTextAsync(broken, "not a zip", TestContext.Current.CancellationToken);
        h.Dialogs.OpenFileResults.Enqueue(broken);
        await h.Vm.NewScheduleFromOrderOfServiceCommand.ExecuteAsync(null);
        Assert.Equal("The order of service could not be read", h.Dialogs.Messages[3].Title);

        // Stopped, or nothing chosen.
        h.Dialogs.StopProgress = true;
        h.Dialogs.OpenFileResults.Enqueue(text);
        await h.Vm.NewScheduleFromOrderOfServiceCommand.ExecuteAsync(null);
        await h.Vm.NewScheduleFromOrderOfServiceCommand.ExecuteAsync(null);
        Assert.Equal(4, h.Dialogs.Messages.Count);
    });

    [Fact]
    public Task A_schedule_with_one_item_and_unsaved_changes_kept() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        using var server = new FakeAiServer(
            FakeAiServer.OpenAiToolCall("call_1", "create_schedule", new { items = new object[] { new { type = "text", title = "Only", text = "x" } } }),
            FakeAiServer.OpenAiText("Done."));
        UseServer(h, server);
        h.Vm.InsertItem(new TextItem("Mine", "m"), 0);

        // Keeping the current changes stops before anything is asked.
        h.Dialogs.ConfirmResults.Enqueue(false);
        await h.Vm.NewScheduleFromOrderOfServiceCommand.ExecuteAsync(null);
        Assert.Empty(h.Dialogs.FileRequests);

        h.Dialogs.ConfirmResults.Enqueue(true);
        var text = h.Data.File("order.txt");
        await File.WriteAllTextAsync(text, "Only", TestContext.Current.CancellationToken);
        h.Dialogs.OpenFileResults.Enqueue(text);
        await h.Vm.NewScheduleFromOrderOfServiceCommand.ExecuteAsync(null);
        Assert.Equal("Made a schedule with 1 item. Check it, then save it.", h.Vm.StatusText);
    });
}
