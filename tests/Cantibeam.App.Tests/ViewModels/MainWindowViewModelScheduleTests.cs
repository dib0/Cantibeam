using Cantibeam.App.Services;
using Cantibeam.Core.Recovery;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;

namespace Cantibeam.App.Tests.ViewModels;

public sealed class MainWindowViewModelScheduleTests
{
    private static Task<MainHarness> WithItemsAsync(params string[] titles) => WithItemsCoreAsync(titles);

    private static async Task<MainHarness> WithItemsCoreAsync(string[] titles)
    {
        var h = await MainHarness.CreateAsync();
        foreach (var title in titles)
        {
            h.Vm.InsertItem(new TextItem(title, title + " text"), h.Vm.ScheduleItems.Count);
        }

        return h;
    }

    [Fact]
    public Task Items_move_up_and_down_and_are_removed() => UI.Run(async () =>
    {
        using var h = await WithItemsAsync("A", "B", "C");
        var vm = h.Vm;
        vm.SelectedScheduleItem = vm.ScheduleItems[0];
        Assert.False(vm.MoveUpCommand.CanExecute(null));
        Assert.True(vm.MoveDownCommand.CanExecute(null));
        vm.MoveDownCommand.Execute(null);
        Assert.Equal(["B", "A", "C"], vm.ScheduleItems.Select(i => i.Title));
        Assert.Equal("A", vm.SelectedScheduleItem?.Title);
        vm.MoveUpCommand.Execute(null);
        Assert.Equal(["A", "B", "C"], vm.ScheduleItems.Select(i => i.Title));

        vm.MoveItem(vm.ScheduleItems[0], 2);
        Assert.Equal(["B", "C", "A"], vm.ScheduleItems.Select(i => i.Title));
        vm.MoveItem(vm.ScheduleItems[0], 9);
        vm.MoveItem(new TextItem("X", "x"), 0);
        vm.MoveItem(vm.ScheduleItems[1], 1);
        Assert.Equal(["B", "C", "A"], vm.ScheduleItems.Select(i => i.Title));

        // Removing the live item clears the screen, and the next item is selected.
        vm.SelectedScheduleItem = vm.ScheduleItems[1];
        vm.GoLiveCommand.Execute(null);
        vm.RemoveFromScheduleCommand.Execute(null);
        Assert.Equal(["B", "A"], vm.ScheduleItems.Select(i => i.Title));
        Assert.Equal("A", vm.SelectedScheduleItem?.Title);
        Assert.Null(vm.Live.Item);

        vm.RemoveFromScheduleCommand.Execute(null);
        vm.RemoveFromScheduleCommand.Execute(null);
        Assert.Empty(vm.ScheduleItems);
        Assert.Null(vm.SelectedScheduleItem);
        Assert.False(vm.RemoveFromScheduleCommand.CanExecute(null));
    });

    [Fact]
    public Task A_translation_is_chosen_for_a_song_and_shown_under_its_lyrics() => UI.Run(async () =>
    {
        using var h = await WithItemsAsync("Notice");
        var vm = h.Vm;
        var song = new Song { Title = "Amazing Grace", Lyrics = string.Join('\n', "Verse 1", "Amazing grace") };
        song.Translations["Nederlands"] = string.Join('\n', "Verse 1", "Genade zo oneindig groot");
        song.Translations["Deutsch"] = string.Join('\n', "Verse 1", "O Gnade Gottes");
        var item = new SongItem(song);
        vm.InsertItem(item, 1);

        // Items other than a song with translations offer no choice.
        vm.SelectedScheduleItem = vm.ScheduleItems[0];
        Assert.False(vm.HasTranslationOptions);
        Assert.Null(vm.SelectedTranslationOption);

        vm.SelectedScheduleItem = item;
        Assert.True(vm.HasTranslationOptions);
        Assert.Equal([null, "Deutsch", "Nederlands"], vm.TranslationOptions.Select(o => o.Name));
        Assert.Null(vm.SelectedTranslationOption?.Name);
        Assert.Empty(vm.Preview.Slides[0].TranslationLines);

        vm.GoLiveCommand.Execute(null);
        vm.SelectedTranslationOption = vm.TranslationOptions.Single(o => o.Name == "Nederlands");
        Assert.Equal("Nederlands", item.Translation);
        Assert.Equal(["Genade zo oneindig groot"], vm.Preview.Slides[0].TranslationLines);
        Assert.Equal(["Genade zo oneindig groot"], vm.Live.Slides[0].TranslationLines);
        Assert.True(vm.Document.IsModified);

        // The menu's command does the same; an unknown name or the same choice changes nothing.
        vm.ChooseTranslationCommand.Execute("Deutsch");
        Assert.Equal("Deutsch", vm.SelectedTranslationOption?.Name);
        Assert.Equal(["O Gnade Gottes"], vm.Live.Slides[0].TranslationLines);
        vm.ChooseTranslationCommand.Execute("Klingon");
        vm.ChooseTranslationCommand.Execute("Deutsch");
        Assert.Equal("Deutsch", item.Translation);

        vm.UndoCommand.Execute(null);
        Assert.Equal("Nederlands", item.Translation);
        Assert.Equal("Nederlands", vm.SelectedTranslationOption?.Name);
        vm.ChooseTranslationCommand.Execute(null);
        Assert.Null(item.Translation);
        Assert.Empty(vm.Live.Slides[0].TranslationLines);
    });

    [Fact]
    public Task The_order_of_service_follows_the_schedule_in_preview_and_live() => UI.Run(async () =>
    {
        using var h = await WithItemsAsync("Welcome", "Sermon");
        var vm = h.Vm;
        vm.SelectedScheduleItem = vm.ScheduleItems[0];
        vm.AddOverviewCommand.Execute(null);
        var overview = Assert.IsType<OverviewItem>(vm.ScheduleItems[1]);
        Assert.Equal("Order of service", overview.Title);
        Assert.Same(overview, vm.SelectedScheduleItem);
        Assert.Equal(["Welcome", "Sermon"], vm.Preview.Slides[0].Lines);

        vm.GoLiveCommand.Execute(null);
        vm.InsertItem(new TextItem("Blessing", "x"), vm.ScheduleItems.Count);
        Assert.Equal(["Welcome", "Sermon", "Blessing"], vm.Live.Slides[0].Lines);
        vm.SelectedScheduleItem = overview;
        vm.ScheduleItems.Insert(0, new TextItem("Prayer", "x")); // As an Undo does: the selection stays.
        Assert.Equal(["Prayer", "Welcome", "Sermon", "Blessing"], vm.Preview.Slides[0].Lines);
    });

    [Fact]
    public Task The_hymn_board_follows_the_order_and_the_verses_live() => UI.Run(async () =>
    {
        using var h = await WithItemsAsync("Welcome");
        var vm = h.Vm;
        var psalm = new SongItem(new Core.Songs.Song { Title = "Zoals het hert", SongBook = "Psalm", SongNumber = "42", Lyrics = "1\nOne\n\n2\nTwo\n\n3\nThree" });
        var opwekking = new SongItem(new Core.Songs.Song { Title = "Tienduizend redenen", SongBook = "Opwekking", SongNumber = "733", Lyrics = "Verse 1\nBless" });
        vm.InsertItem(psalm, 1);
        vm.InsertItem(opwekking, 2);
        vm.SelectedScheduleItem = vm.ScheduleItems[0];
        vm.AddHymnBoardCommand.Execute(null);
        var board = Assert.IsType<OverviewItem>(vm.ScheduleItems[1]);
        Assert.True(board.IsHymnBoard);
        Assert.Equal("Hymn board", board.Title);
        Assert.Equal(["Psalm 42", "Opwekking 733"], vm.Preview.Slides[0].Lines);
        vm.GoLiveCommand.Execute(null);

        // Verses chosen for a song appear on the live hymn board at once.
        vm.SelectedScheduleItem = psalm;
        vm.ChooseVersesCommand.Execute("1, 3");
        Assert.Equal(["Psalm 42: 1, 3", "Opwekking 733"], vm.Live.Slides[0].Lines);

        // Another order too, and an Undo puts it back.
        vm.ScheduleItems.Move(vm.ScheduleItems.IndexOf(opwekking), vm.ScheduleItems.IndexOf(psalm));
        Assert.Equal(["Opwekking 733", "Psalm 42: 1, 3"], vm.Live.Slides[0].Lines);
        vm.UndoCommand.Execute(null);
        Assert.Same(board, vm.Live.Item);
        Assert.Equal(["Psalm 42", "Opwekking 733"], vm.Live.Slides[0].Lines);

        // An Undo that restores the board keeps it a hymn board.
        vm.SelectedScheduleItem = board;
        vm.RemoveFromScheduleCommand.Execute(null);
        vm.UndoCommand.Execute(null);
        Assert.Contains(vm.ScheduleItems, i => i is OverviewItem { IsHymnBoard: true });
    });

    [Fact]
    public Task A_schedule_starts_from_the_standard_liturgy_or_a_saved_template() => UI.Run(async () =>
    {
        using var h = await WithItemsAsync("Welcome", "Coffee");
        var vm = h.Vm;
        var folder = h.Data.Services.Paths.TemplatesDirectory;

        // Cancel changes nothing.
        await vm.NewScheduleFromTemplateCommand.ExecuteAsync(null);
        Assert.Equal(["Welcome", "Coffee"], vm.ScheduleItems.Select(i => i.Title));

        // Save the schedule on screen as a template, in the same window, and start from the standard liturgy.
        h.Dialogs.TemplatePick = async t =>
        {
            Assert.True(t.HasCurrent);
            Assert.Equal("Standard liturgy", t.SelectedTemplate!.ToString());
            Assert.False(t.DeleteCommand.CanExecute(null));
            Assert.False(t.SaveCurrentCommand.CanExecute(null));
            t.NewName = "Coffee service";
            await t.SaveCurrentCommand.ExecuteAsync(null);
            Assert.Equal("Saved the template “Coffee service”.", t.Status);
            Assert.Equal("Coffee service", t.SelectedTemplate!.ToString());
            Assert.Equal(string.Empty, t.NewName);
            t.SelectedTemplate = t.Templates[0];
            return true;
        };
        h.Dialogs.ConfirmResults.Enqueue(true);
        await vm.NewScheduleFromTemplateCommand.ExecuteAsync(null);
        Assert.Equal(ScheduleTemplates.StandardOrder, vm.ScheduleItems.Select(i => i.Title));
        Assert.True(vm.Document.IsModified);
        Assert.Null(vm.Document.SavePath);
        Assert.Equal("Made a schedule from “Standard liturgy”. Add the songs and readings, then save it.", vm.StatusText);

        // A saved template; then delete it.
        h.Dialogs.TemplatePick = t =>
        {
            t.SelectedTemplate = t.Templates.Single(e => e.Name == "Coffee service");
            Assert.True(t.CanUse);
            return Task.FromResult(true);
        };
        h.Dialogs.ConfirmResults.Enqueue(true);
        await vm.NewScheduleFromTemplateCommand.ExecuteAsync(null);
        Assert.Equal(["Welcome", "Coffee"], vm.ScheduleItems.Select(i => i.Title));

        h.Dialogs.TemplatePick = t =>
        {
            t.SelectedTemplate = t.Templates.Single(e => e.Name == "Coffee service");
            t.DeleteCommand.Execute(null);
            Assert.Equal("Deleted the template “Coffee service”.", t.Status);
            Assert.Single(t.Templates);
            return Task.FromResult(false);
        };
        await vm.NewScheduleFromTemplateCommand.ExecuteAsync(null);
        Assert.Empty(ScheduleTemplates.List(folder));

        // A template that cannot be read says so.
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "Broken.cbschedule"), "not a zip", TestContext.Current.CancellationToken);
        h.Dialogs.TemplatePick = t =>
        {
            t.SelectedTemplate = t.Templates.Single(e => e.Name == "Broken");
            return Task.FromResult(true);
        };
        h.Dialogs.ConfirmResults.Enqueue(true);
        await vm.NewScheduleFromTemplateCommand.ExecuteAsync(null);
        Assert.Equal("Could not open schedule", h.Dialogs.Messages[^1].Title);
    });

    [Fact]
    public Task Verses_are_chosen_for_a_song_in_this_service_only() => UI.Run(async () =>
    {
        using var h = await WithItemsAsync("Notice");
        var vm = h.Vm;
        var song = new Song { Title = "Psalm 42", Lyrics = "Verse 1\nFirst line\n\nVerse 2\nSecond line\n\nVerse 3\nThird line" };
        var item = new SongItem(song);
        vm.InsertItem(item, 1);

        vm.SelectedScheduleItem = vm.ScheduleItems[0];
        Assert.False(vm.CanChooseVerses);
        vm.ChooseVersesCommand.Execute("1");

        vm.SelectedScheduleItem = item;
        Assert.True(vm.CanChooseVerses);
        Assert.Equal(string.Empty, vm.SongVerses);
        Assert.Equal("Leave empty for the whole song. This song has verses 1, 2, 3.", vm.VersesHint);
        Assert.Equal(3, vm.Preview.Slides.Count);

        vm.ChooseVersesCommand.Execute("1 en 3");
        Assert.Equal("1, 3", item.Verses);
        Assert.Equal("1, 3", vm.SongVerses);
        Assert.Equal("Psalm 42: 1, 3", item.Title);
        Assert.Equal(["First line", "Third line"], vm.Preview.Slides.Select(s => s.Lines[0]));
        Assert.Equal("Verses 1, 3 of “Psalm 42” are sung.", vm.StatusText);
        Assert.True(vm.Document.IsModified);
        Assert.Equal(string.Empty, song.Sequence);

        // Not numbers: nothing changes and the box shows the choice again.
        vm.SongVerses = "some";
        vm.ChooseVersesCommand.Execute("some");
        Assert.Equal("1, 3", item.Verses);
        Assert.Equal("1, 3", vm.SongVerses);
        Assert.Equal("Write the verses as numbers, such as 1, 3, 5 or 1-3.", vm.StatusText);
        vm.ChooseVersesCommand.Execute("1,3"); // The same choice is no new change.

        vm.UndoCommand.Execute(null);
        Assert.Null(item.Verses);
        vm.ChooseVersesCommand.Execute("2");
        vm.ChooseVersesCommand.Execute(" ");
        Assert.Null(item.Verses);
        Assert.Equal("All verses of “Psalm 42” are sung.", vm.StatusText);
    });

    [Fact]
    public Task An_announcement_shows_its_own_background_and_the_change_can_be_undone() => UI.Run(async () =>
    {
        using var h = await WithItemsAsync("Welcome");
        var vm = h.Vm;
        var welcome = (TextItem)vm.ScheduleItems[0];
        vm.SelectedScheduleItem = welcome;
        var themeBackground = vm.Preview.Theme!.BackgroundPath;

        var picture = TestFiles.Png(h.Data.File("sunrise.png"));
        h.Dialogs.EditAnnouncement = (_, _) => new Cantibeam.App.ViewModels.AnnouncementViewModel("Welcome", "Good morning", picture, "sunrise.png");
        await vm.EditScheduleItemCommand.ExecuteAsync(null);
        Assert.Equal((null, null), h.Dialogs.AnnouncementBackground);
        Assert.Equal((picture, "sunrise.png"), (welcome.BackgroundPath, welcome.BackgroundName));
        Assert.Equal((Cantibeam.Core.Themes.BackgroundKind.Image, picture), (vm.Preview.Theme!.BackgroundKind, vm.Preview.Theme.BackgroundPath));

        // Live, the picture is shown too, and the editor opens with it.
        vm.GoLiveCommand.Execute(null);
        Assert.Equal(picture, vm.Live.Theme?.BackgroundPath);
        h.Dialogs.EditAnnouncement = (_, _) => null;
        await vm.EditScheduleItemCommand.ExecuteAsync(null);
        Assert.Equal((picture, "sunrise.png"), h.Dialogs.AnnouncementBackground);

        // A background that is gone marks the item, by the name it was chosen under.
        File.Delete(picture);
        var missing = h.Data.File("gone.mp4");
        h.Dialogs.EditAnnouncement = (_, _) => new Cantibeam.App.ViewModels.AnnouncementViewModel("Welcome", "Good morning", missing, "Waves.mp4");
        await vm.EditScheduleItemCommand.ExecuteAsync(null);
        Assert.Equal("The file Waves.mp4 was not found.", welcome.Problem);
        Assert.Equal(Cantibeam.Core.Themes.BackgroundKind.Video, vm.Live.Theme?.BackgroundKind);

        vm.UndoCommand.Execute(null);
        vm.UndoCommand.Execute(null);
        Assert.Null(welcome.BackgroundPath);
        Assert.Null(welcome.Problem);
        Assert.Equal(themeBackground, vm.Preview.Theme!.BackgroundPath);
    });

    [Fact]
    public Task An_announcement_has_a_title_line_and_a_qr_code_that_can_be_undone() => UI.Run(async () =>
    {
        using var h = await WithItemsAsync("Welcome");
        var vm = h.Vm;
        var welcome = (TextItem)vm.ScheduleItems[0];
        vm.SelectedScheduleItem = welcome;
        h.Dialogs.EditAnnouncement = (_, _) => new Cantibeam.App.ViewModels.AnnouncementViewModel("Welcome", string.Empty) { Heading = " Youth weekend ", Link = "https://example.org/youth" };
        await vm.EditScheduleItemCommand.ExecuteAsync(null);
        Assert.Equal(("Youth weekend", "https://example.org/youth"), (welcome.Heading, welcome.Link));
        Assert.Equal("Youth weekend", vm.Preview.Slides[0].Heading);
        Assert.Equal("https://example.org/youth", vm.Preview.Slides[0].QrLink);

        h.Dialogs.EditAnnouncement = (_, _) => null;
        await vm.EditScheduleItemCommand.ExecuteAsync(null);
        Assert.Equal(("Youth weekend", "https://example.org/youth"), h.Dialogs.AnnouncementExtras);
        vm.UndoCommand.Execute(null);
        Assert.Null(welcome.Heading);
        Assert.Null(welcome.Link);

        h.Dialogs.EditAnnouncement = (_, _) => new Cantibeam.App.ViewModels.AnnouncementViewModel(" ", "Text") { Heading = "  ", Link = "https://example.org" };
        await vm.AddAnnouncementCommand.ExecuteAsync(null);
        var added = (TextItem)vm.ScheduleItems[^1];
        Assert.Null(added.Heading);
        Assert.Equal("https://example.org", added.Link);
    });

    [Fact]
    public Task A_new_announcement_takes_the_background_chosen_for_it() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var picture = TestFiles.Png(h.Data.File("notices.png"));
        h.Dialogs.EditAnnouncement = (_, _) => new Cantibeam.App.ViewModels.AnnouncementViewModel(" ", "Coffee", picture);
        await h.Vm.AddAnnouncementCommand.ExecuteAsync(null);
        var added = Assert.IsType<TextItem>(Assert.Single(h.Vm.ScheduleItems));
        Assert.Equal(("Announcement", picture, "notices.png"), (added.Title, added.BackgroundPath, added.BackgroundName));
        Assert.Null(added.Problem);
    });

    [Fact]
    public Task The_live_item_can_stay_on_screen_when_removed() => UI.Run(async () =>
    {
        using var h = await WithItemsAsync("A", "B");
        h.Settings.ClearLiveOnRemove = false;
        h.Vm.GoLiveCommand.Execute(null);
        h.Vm.RemoveFromScheduleCommand.Execute(null);
        Assert.Equal("B", h.Vm.Live.Item?.Title);
    });

    [Fact]
    public Task A_new_schedule_asks_before_discarding_changes() => UI.Run(async () =>
    {
        using var h = await WithItemsAsync("A");
        h.Dialogs.ConfirmResults.Enqueue(false);
        await h.Vm.NewScheduleCommand.ExecuteAsync(null);
        Assert.Single(h.Vm.ScheduleItems);
        Assert.Equal("Unsaved schedule", h.Dialogs.Confirms.Single().Title);

        h.Vm.GoLiveCommand.Execute(null);
        h.Dialogs.ConfirmResults.Enqueue(true);
        await h.Vm.NewScheduleCommand.ExecuteAsync(null);
        Assert.Empty(h.Vm.ScheduleItems);
        Assert.Null(h.Vm.Live.Item);
        Assert.Equal("Cantibeam - Untitled schedule", h.Vm.WindowTitle);

        // An empty schedule is discarded without asking.
        await h.Vm.NewScheduleCommand.ExecuteAsync(null);
        Assert.Equal(2, h.Dialogs.Confirms.Count);
        Assert.True(await h.Vm.ConfirmDiscardAsync());
    });

    [Fact]
    public Task Unsaved_changes_can_be_saved_before_the_schedule_goes() => UI.Run(async () =>
    {
        using var h = await WithItemsAsync("A");
        var path = h.Data.File("Sunday.cbschedule");

        // Without a file it asks for one; cancelling there keeps the schedule.
        h.Dialogs.SaveChoices.Enqueue(UnsavedChoice.Save);
        h.Dialogs.SaveFileResults.Enqueue(null);
        Assert.False(await h.Vm.ConfirmDiscardAsync());

        // A file that cannot be written does not lose the changes either.
        h.Dialogs.SaveChoices.Enqueue(UnsavedChoice.Save);
        h.Dialogs.SaveFileResults.Enqueue(h.Data.Root);
        Assert.False(await h.Vm.ConfirmDiscardAsync());
        Assert.Equal("Could not save schedule", h.Dialogs.Messages.Single().Title);

        h.Dialogs.SaveChoices.Enqueue(UnsavedChoice.Cancel);
        Assert.False(await h.Vm.ConfirmDiscardAsync());

        h.Dialogs.SaveChoices.Enqueue(UnsavedChoice.Save);
        h.Dialogs.SaveFileResults.Enqueue(path);
        Assert.True(await h.Vm.ConfirmDiscardAsync());
        Assert.True(File.Exists(path));
        Assert.True(await h.Vm.ConfirmDiscardAsync()); // Saved: nothing to ask.
        Assert.Equal(4, h.Dialogs.Confirms.Count);
    });

    [Fact]
    public Task Schedules_are_saved_and_opened_again() => UI.Run(async () =>
    {
        using var h = await WithItemsAsync("Welcome", "Notices");
        var vm = h.Vm;
        var path = h.Data.File("Sunday.cbschedule");

        // Save asks for a name the first time.
        h.Dialogs.SaveFileResults.Enqueue(path);
        await vm.SaveScheduleCommand.ExecuteAsync(null);
        Assert.StartsWith("Service ", h.Dialogs.SaveSuggestions.Single(), StringComparison.Ordinal);
        Assert.True(File.Exists(path));
        Assert.Equal("Saved Sunday.cbschedule.", vm.StatusText);

        // A cancelled save leaves things as they are.
        await vm.SaveScheduleAsCommand.ExecuteAsync(null);
        Assert.Equal("Saved Sunday.cbschedule.", vm.StatusText);

        // Opening: the changed schedule must be confirmed away first.
        h.Dialogs.ConfirmResults.Enqueue(true);
        h.Dialogs.OpenFileResults.Enqueue(path);
        await vm.OpenScheduleCommand.ExecuteAsync(null);
        Assert.Equal(["Welcome", "Notices"], vm.ScheduleItems.Select(i => i.Title));
        Assert.Equal("Cantibeam - Sunday", vm.WindowTitle);
        Assert.Equal("Opened Sunday.cbschedule.", vm.StatusText);
        Assert.Equal(Path.GetDirectoryName(path), h.Settings.LastScheduleDirectory);
        Assert.Equal("Welcome", vm.SelectedScheduleItem?.Title);

        // Saving again goes straight to the same file.
        vm.InsertItem(new TextItem("Third", "t"), 2);
        Assert.Equal("Cantibeam - Sunday *", vm.WindowTitle);
        var saves = h.Dialogs.SaveSuggestions.Count;
        await vm.SaveScheduleCommand.ExecuteAsync(null);
        Assert.Equal(saves, h.Dialogs.SaveSuggestions.Count);
        Assert.Equal(3, (await ScheduleFile.LoadAsync(path, h.Data.Paths.MediaDirectory, TestContext.Current.CancellationToken)).Items.Count);

        // Cancelling the open dialog keeps the schedule.
        h.Dialogs.ConfirmResults.Enqueue(true);
        await vm.OpenScheduleCommand.ExecuteAsync(null);
        Assert.Equal(3, vm.ScheduleItems.Count);

        // Saving into a folder that does not exist is reported.
        h.Dialogs.SaveFileResults.Enqueue(Path.Combine(h.Data.Root, "nowhere", "x.cbschedule"));
        await vm.SaveScheduleAsCommand.ExecuteAsync(null);
        Assert.Equal("Could not save schedule", h.Dialogs.Messages.Single().Title);
    });

    [Fact]
    public Task Media_from_an_opened_schedule_are_unpacked_outside_the_media_tab() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        var picture = TestFiles.Png(h.Data.File("photo.png"));
        var schedule = new Schedule();
        schedule.Items.Add(new ImageItem(picture));
        var path = h.Data.File("pictures.cbschedule");
        await ScheduleFile.SaveAsync(schedule, path, embedMedia: true, TestContext.Current.CancellationToken);

        await vm.OpenScheduleFileAsync(path);

        var item = Assert.IsType<ImageItem>(Assert.Single(vm.ScheduleItems));
        Assert.StartsWith(h.Data.Paths.EmbeddedMediaDirectory, item.Path, StringComparison.Ordinal);
        Assert.Equal("photo.png", item.FileName);
        await vm.RefreshMediaCommand.ExecuteAsync(null);
        Assert.Empty(vm.MediaFiles);
    });

    [Fact]
    public Task Damaged_or_missing_schedules_are_reported_in_plain_words() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var damaged = h.Data.File("damaged.cbschedule");
        await File.WriteAllTextAsync(damaged, "this is no zip", TestContext.Current.CancellationToken);
        await h.Vm.OpenScheduleFileAsync(damaged);
        Assert.Equal(("Could not open schedule", "damaged.cbschedule is not a Cantibeam or Quelea schedule, or it is damaged."), h.Dialogs.Messages[0]);

        await h.Vm.OpenScheduleFileAsync(h.Data.File("missing.cbschedule"));
        Assert.Equal("Could not open schedule", h.Dialogs.Messages[1].Title);
        Assert.Contains("missing.cbschedule", h.Dialogs.Messages[1].Message, StringComparison.Ordinal);
    });

    [Fact]
    public Task Quelea_schedules_are_imported() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        var qsch = TestFiles.QueleaSchedule(h.Data.File("old.qsch"));
        h.Dialogs.OpenFileResults.Enqueue(qsch);
        await vm.ImportQueleaScheduleCommand.ExecuteAsync(null);
        Assert.Equal("Quelea Song", Assert.Single(vm.ScheduleItems).Title);
        Assert.Equal("Imported a Quelea schedule with 1 item.", vm.StatusText);
        Assert.Equal("Quelea schedule", h.Dialogs.FileRequests[^1].Filters.Single().Name);

        // Saving a Quelea schedule asks for a new Cantibeam file.
        await vm.SaveScheduleCommand.ExecuteAsync(null);
        Assert.Single(h.Dialogs.SaveSuggestions);

        var skipped = TestFiles.QueleaSchedule(h.Data.File("skips.qsch"), withUnknownItem: true);
        await vm.OpenScheduleFileAsync(skipped);
        Assert.EndsWith("skipped.", vm.StatusText, StringComparison.Ordinal);

        // An imported Quelea schedule counts as unsaved. Nothing chosen: nothing changes.
        var count = vm.ScheduleItems.Count;
        h.Dialogs.ConfirmResults.Enqueue(true);
        await vm.ImportQueleaScheduleCommand.ExecuteAsync(null);
        Assert.Equal(count, vm.ScheduleItems.Count);
    });

    [Fact]
    public Task Commands_that_replace_the_schedule_stop_when_changes_are_kept() => UI.Run(async () =>
    {
        using var h = await WithItemsAsync("Keep me");
        h.Dialogs.ConfirmResults.Enqueue(false);
        await h.Vm.OpenScheduleCommand.ExecuteAsync(null);
        h.Dialogs.ConfirmResults.Enqueue(false);
        await h.Vm.ImportQueleaScheduleCommand.ExecuteAsync(null);
        Assert.Empty(h.Dialogs.FileRequests);
        Assert.Equal("Keep me", Assert.Single(h.Vm.ScheduleItems).Title);
    });

    [Fact]
    public Task Unsaved_changes_are_copied_for_crash_recovery() => UI.Run(async () =>
    {
        using var h = await WithItemsAsync("Precious");
        var recovery = h.Data.Paths.RecoveryDirectory;
        await UI.WaitFor(() => Directory.EnumerateFiles(recovery, "*.schedule").Any(), what: "the recovery copy");

        // Saved: the copy is no longer needed.
        h.Dialogs.SaveFileResults.Enqueue(h.Data.File("saved.cbschedule"));
        await h.Vm.SaveScheduleCommand.ExecuteAsync(null);
        await UI.WaitFor(() => !Directory.EnumerateFiles(recovery, "*.schedule").Any(), what: "the recovery copy to go");
    });

    [Fact]
    public Task After_a_crash_the_schedule_and_song_draft_are_offered() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        await LeaveCrashedSessionAsync(h, withSchedule: true, songTitle: "Half done");
        h.Dialogs.ConfirmResults.Enqueue(true);
        h.Dialogs.ConfirmResults.Enqueue(true);
        h.Dialogs.EditSong = song => song;

        await h.Vm.InitialiseAsync();

        Assert.Equal("Restore unsaved work", h.Dialogs.Confirms[0].Title);
        Assert.Contains("“Crashed”", h.Dialogs.Confirms[0].Message, StringComparison.Ordinal);
        Assert.Equal(["Lost item"], h.Vm.ScheduleItems.Select(i => i.Title));
        Assert.EndsWith(" *", h.Vm.WindowTitle, StringComparison.Ordinal);
        Assert.Contains("“Half done”", h.Dialogs.Confirms[1].Message, StringComparison.Ordinal);
        Assert.Equal("Half done", h.Dialogs.EditedSongs.Single().Title);
        Assert.Equal(1, await h.Data.Services.Songs.CountAsync(TestContext.Current.CancellationToken));

        // Offered once only.
        Assert.Empty(h.Data.Services.Recovery.FindLeftovers());
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_recovered_edit_of_a_schedule_song_does_not_change_the_library(bool scheduleRestored) => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var ct = TestContext.Current.CancellationToken;
        var stored = await h.Data.AddSongAsync("Grace");
        var words = stored.Lyrics;
        using (var crashed = new RecoveryStore(h.Data.Paths.RecoveryDirectory, "999999-20000101000000", _ => false))
        {
            if (scheduleRestored)
            {
                var schedule = new Schedule { IsModified = true };
                schedule.Items.Add(new TextItem("Welcome", "text"));
                schedule.Items.Add(new SongItem(stored.Clone()));
                await crashed.SaveScheduleAsync(schedule, ct);
                h.Dialogs.ConfirmResults.Enqueue(true);
            }

            var draft = stored.Clone();
            draft.Title = "Grace tonight";
            draft.Lyrics = "Verse 1\nUnfinished";
            await crashed.SaveSongDraftAsync(draft, forSchedule: true, ct);
        }

        h.Dialogs.ConfirmResults.Enqueue(true);
        h.Dialogs.EditSong = song => song;
        await h.Vm.InitialiseAsync();

        Assert.Equal("Verse 1\nUnfinished", h.Dialogs.EditedSongs.Single().Lyrics);
        Assert.Equal(scheduleRestored ? ["Welcome", "Grace tonight"] : ["Grace tonight"], h.Vm.ScheduleItems.Select(i => i.Title));
        Assert.Equal(words, (await h.Data.Services.Songs.GetAsync(stored.Id, ct))!.Lyrics);
        Assert.Equal(1, await h.Data.Services.Songs.CountAsync(ct));
    });

    [Fact]
    public Task Declined_recovery_is_discarded_and_an_untitled_draft_is_named() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        await LeaveCrashedSessionAsync(h, withSchedule: true, songTitle: string.Empty);
        h.Dialogs.ConfirmResults.Enqueue(false);
        h.Dialogs.ConfirmResults.Enqueue(false);
        await h.Vm.InitialiseAsync();
        Assert.Empty(h.Vm.ScheduleItems);
        Assert.Contains("“Untitled”", h.Dialogs.Confirms[1].Message, StringComparison.Ordinal);
        Assert.Empty(h.Dialogs.EditedSongs);
        Assert.Empty(h.Data.Services.Recovery.FindLeftovers());
    });

    [Fact]
    public Task A_damaged_recovery_copy_is_reported() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        await LeaveCrashedSessionAsync(h, withSchedule: true, songTitle: "Still wanted");
        var copy = Directory.EnumerateFiles(h.Data.Paths.RecoveryDirectory, "*.schedule").Single();
        await File.WriteAllTextAsync(copy, "damaged", TestContext.Current.CancellationToken);
        h.Dialogs.ConfirmResults.Enqueue(true);
        h.Dialogs.ConfirmResults.Enqueue(true);
        h.Dialogs.EditSong = song => song;
        await h.Vm.InitialiseAsync();
        Assert.Equal("Restore unsaved work", h.Dialogs.Messages.Single().Title);
        Assert.StartsWith("The unsaved work could not be restored", h.Dialogs.Messages.Single().Message, StringComparison.Ordinal);

        // The song draft of the same session is still offered.
        Assert.Equal("Still wanted", h.Dialogs.EditedSongs.Single().Title);
    });

    [Fact]
    public Task Every_crashed_session_is_offered_and_a_second_schedule_waits_for_the_next_start() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        await LeaveCrashedSessionAsync(h, withSchedule: false, songTitle: "First draft", id: "999997-20000101000000");
        await LeaveCrashedSessionAsync(h, withSchedule: false, songTitle: "Second draft", id: "999998-20000101000000");
        await LeaveCrashedSessionAsync(h, withSchedule: true, songTitle: null, id: "999996-20000101000000");
        await LeaveCrashedSessionAsync(h, withSchedule: true, songTitle: null, id: "999995-20000101000000");
        for (var i = 0; i < 3; i++)
        {
            h.Dialogs.ConfirmResults.Enqueue(true);
        }

        h.Dialogs.EditSong = song => song;
        await h.Vm.InitialiseAsync();

        // Both drafts and one schedule were offered; the other schedule was not put over the restored one.
        Assert.Equal(3, h.Dialogs.Confirms.Count);
        Assert.Equal(["First draft", "Second draft"], h.Dialogs.EditedSongs.Select(s => s.Title).Order(StringComparer.Ordinal));
        Assert.Equal(["Lost item"], h.Vm.ScheduleItems.Select(i => i.Title));
        var waiting = Assert.Single(h.Data.Services.Recovery.FindLeftovers());
        Assert.True(waiting.HasSchedule);
    });

    /// <summary>Leaves copies behind as a Cantibeam that stopped without closing would.</summary>
    private static async Task LeaveCrashedSessionAsync(MainHarness h, bool withSchedule, string? songTitle, string id = "999999-20000101000000")
    {
        using var crashed = new RecoveryStore(h.Data.Paths.RecoveryDirectory, id, _ => false);
        if (withSchedule)
        {
            var schedule = new Schedule { FilePath = Path.Combine(h.Data.Root, "Crashed.cbschedule"), IsModified = true };
            schedule.Items.Add(new TextItem("Lost item", "text"));
            await crashed.SaveScheduleAsync(schedule, TestContext.Current.CancellationToken);
        }

        if (songTitle is not null)
        {
            await crashed.SaveSongDraftAsync(new Song { Title = songTitle, Lyrics = "Verse 1\nUnfinished" }, cancellationToken: TestContext.Current.CancellationToken);
        }
    }
}
