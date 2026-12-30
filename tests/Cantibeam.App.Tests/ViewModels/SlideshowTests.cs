using Cantibeam.App.ViewModels;
using Cantibeam.Core.Schedules;

namespace Cantibeam.App.Tests.ViewModels;

public class SlideshowTests
{
    private static ImageGroupItem Group(TestData data, int seconds, bool loop) =>
        new("Photos", [TestFiles.Png(data.File("a.png")), TestFiles.Png(data.File("b.png")), TestFiles.Png(data.File("c.png"))]) { AdvanceSeconds = seconds, Loop = loop };

    [Fact]
    public Task A_timed_group_moves_on_by_itself_loops_and_holds_on_black() => UI.Run(async () =>
    {
        using var data = await TestData.CreateAsync();
        using var live = new LiveController();
        var group = Group(data, 5, loop: true);
        live.Show(group, group.BuildSlides(new SlideOptions()), null, 0);
        Assert.Equal(TimeSpan.FromSeconds(5), live.SlideshowInterval);
        Assert.True(live.IsSlideshowRunning);

        Assert.True(live.AdvanceSlideshow());
        Assert.Equal(1, live.Deck.SelectedIndex);
        Assert.True(live.AdvanceSlideshow());
        Assert.True(live.AdvanceSlideshow()); // past the last: the first again
        Assert.Equal(0, live.Deck.SelectedIndex);

        live.IsBlack = true;
        Assert.False(live.AdvanceSlideshow());
        live.IsLogoShown = true;
        Assert.False(live.AdvanceSlideshow());
        live.IsLogoShown = false;
        Assert.True(live.AdvanceSlideshow());

        // Without looping it stops on the last picture.
        group.Loop = false;
        live.Deck.SelectedIndex = 2;
        Assert.False(live.AdvanceSlideshow());
        Assert.Equal(2, live.Deck.SelectedIndex);
        Assert.False(live.IsSlideshowRunning);

        // A manual change starts the wait again.
        live.Deck.SelectedIndex = 0;
        Assert.True(live.IsSlideshowRunning);

        // The real timer moves it on.
        group.AdvanceSeconds = 1;
        live.RestartSlideshow();
        await UI.WaitFor(() => live.Deck.SelectedIndex == 1, 5000, "the slideshow to move on");

        // Something else live: no slideshow.
        var manual = Group(data, 0, loop: false);
        live.Show(manual, manual.BuildSlides(new SlideOptions()), null, 0);
        Assert.Null(live.SlideshowInterval);
        Assert.False(live.IsSlideshowRunning);
        Assert.False(live.AdvanceSlideshow());
        live.Clear(remember: false);
        Assert.False(live.IsSlideshowRunning);
    });

    [Fact]
    public Task Editing_a_group_sets_its_timing_with_undo() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        var group = Group(h.Data, 0, loop: false);
        vm.InsertItem(group, 0);
        vm.SelectedScheduleItem = group;
        Assert.True(vm.EditScheduleItemCommand.CanExecute(null));

        await vm.EditScheduleItemCommand.ExecuteAsync(null); // cancelled
        Assert.False(group.IsSlideshow);

        vm.GoLiveCommand.Execute(null);
        Assert.False(vm.LiveControl.IsSlideshowRunning);
        h.Dialogs.SlideshowEdit = e => (e.Title, e.IsTimed, e.SecondsValue, e.Loop) = ("Welcome loop", true, 10, true);
        await vm.EditScheduleItemCommand.ExecuteAsync(null);
        Assert.Equal(("Welcome loop", 10, true), (group.Title, group.AdvanceSeconds, group.Loop));
        Assert.True(vm.LiveControl.IsSlideshowRunning); // live already: it starts moving
        Assert.Equal("Welcome loop", vm.ScheduleItems[0].Title);

        vm.UndoCommand.Execute(null);
        Assert.Equal(("Photos", 0, false), (group.Title, group.AdvanceSeconds, group.Loop));
        Assert.False(vm.LiveControl.IsSlideshowRunning);
        vm.RedoCommand.Execute(null);
        Assert.Equal(10, group.AdvanceSeconds);

        // An empty name keeps the old one.
        h.Dialogs.SlideshowEdit = e => (e.Title, e.IsTimed) = (" ", false);
        await vm.EditScheduleItemCommand.ExecuteAsync(null);
        Assert.Equal(("Welcome loop", 0), (group.Title, group.AdvanceSeconds));
    });

    [Fact]
    public Task A_timed_presentation_starts_when_its_pages_are_there_and_loops() => UI.Run(async () =>
    {
        using var data = await TestData.CreateAsync();
        using var live = new LiveController();
        var deck = new PresentationItem(data.File("news.pptx")) { AdvanceSeconds = 5, Loop = true };
        live.Show(deck, deck.BuildSlides(new SlideOptions()), null, 0);
        Assert.False(live.IsSlideshowRunning); // one slide: still preparing

        deck.Pages = [TestFiles.Png(data.File("1.png")), TestFiles.Png(data.File("2.png"))];
        live.Reload(deck, deck.BuildSlides(new SlideOptions()), null, 0);
        Assert.True(live.IsSlideshowRunning);
        Assert.True(live.AdvanceSlideshow());
        Assert.Equal(1, live.Deck.SelectedIndex);
        Assert.True(live.AdvanceSlideshow());
        Assert.Equal(0, live.Deck.SelectedIndex);
    });

    [Fact]
    public Task Editing_a_presentation_sets_its_timing_with_undo() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        var deck = new PresentationItem(h.Data.File("news.pdf"));
        vm.InsertItem(deck, 0);
        vm.SelectedScheduleItem = deck;
        Assert.True(vm.EditScheduleItemCommand.CanExecute(null));

        h.Dialogs.SlideshowEdit = e =>
        {
            Assert.False(e.CanRename);
            (e.IsTimed, e.SecondsValue, e.Loop) = (true, 10, true);
        };
        await vm.EditScheduleItemCommand.ExecuteAsync(null);
        Assert.Equal((10, true), (deck.AdvanceSeconds, deck.Loop));
        vm.UndoCommand.Execute(null);
        Assert.Equal((0, false), (deck.AdvanceSeconds, deck.Loop));
    });

    private static PresentationItem Deck(MainHarness h, int slides = 4) => new(h.Data.File("news.pdf"))
    {
        Pages = [.. Enumerable.Range(1, slides).Select(i => TestFiles.Png(h.Data.File($"{i:D3}.png")))],
    };

    [Fact]
    public Task The_slides_of_a_presentation_are_chosen_by_number_or_by_picture() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        using var vm = new SlideshowViewModel("news.pdf", 0, false, slides: true, Deck(h));
        Assert.All(vm.SlideChoices, c => Assert.True(c.IsChosen));
        Assert.Null(vm.ChosenSlides);
        await vm.LoadPicturesAsync();
        Assert.All(vm.SlideChoices, c => Assert.NotNull(c.Picture));

        vm.SlideChoices[1].IsChosen = false;
        Assert.Equal("1, 3, 4", vm.SlidesText);
        vm.SlideChoices[1].IsChosen = true;
        Assert.Equal(string.Empty, vm.SlidesText);

        vm.SlidesText = "4, 1";
        Assert.Equal([true, false, false, true], vm.SlideChoices.Select(c => c.IsChosen));
        vm.SlideChoices[2].IsChosen = true; // The order written by hand stays.
        Assert.Equal("4, 1, 3", vm.ChosenSlides);

        vm.SlidesText = "x";
        Assert.Equal("Write slide numbers, such as 1-3, 5.", vm.SlidesProblem);
        vm.SlidesText = "8";
        Assert.False(vm.IsValid);
        vm.NoSlidesCommand.Execute(null);
        Assert.Equal("Choose at least one slide.", vm.SlidesProblem);
        vm.SlideChoices[3].IsChosen = true;
        Assert.Equal(("4", true), (vm.ChosenSlides, vm.IsValid));
        vm.NoSlidesCommand.Execute(null);
        vm.AllSlidesCommand.Execute(null);
        Assert.Equal((null, true), (vm.ChosenSlides, vm.IsValid));
        Assert.All(vm.SlideChoices, c => Assert.True(c.IsChosen));
    });

    [Fact]
    public Task A_presentation_is_split_in_the_schedule_and_the_live_slide_stays() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        var deck = Deck(h);
        vm.InsertItem(deck, 0);
        Assert.True(vm.IsPresentationPreviewed);
        Assert.False(vm.SplitPresentationCommand.CanExecute(null)); // At its first slide there is nothing to split.
        vm.GoLiveCommand.Execute(null);
        vm.Live.SelectedIndex = 3;
        var live = vm.Live.CurrentSlide!.ImagePath;
        vm.Preview.SelectedIndex = 2;
        Assert.True(vm.SplitPresentationCommand.CanExecute(null));
        vm.SplitPresentationCommand.Execute(null);

        Assert.Equal(["1, 2", "3, 4"], vm.ScheduleItems.Cast<PresentationItem>().Select(i => i.SlideNumbers));
        var rest = vm.ScheduleItems[1];
        Assert.Same(rest, vm.SelectedScheduleItem);
        Assert.Same(rest, vm.Live.Item);
        Assert.Equal(live, vm.Live.CurrentSlide!.ImagePath);

        // One step back undoes the whole split.
        vm.UndoCommand.Execute(null);
        Assert.Null(Assert.IsType<PresentationItem>(Assert.Single(vm.ScheduleItems)).SlideNumbers);
        Assert.Same(deck, vm.Live.Item); // The slide stays on screen, as a part of what is there now.
        Assert.Equal((4, live), (vm.Live.Slides.Count, vm.Live.CurrentSlide!.ImagePath));
        vm.RedoCommand.Execute(null);
        Assert.Same(rest, vm.Live.Item);
        Assert.Equal((2, live), (vm.Live.Slides.Count, vm.Live.CurrentSlide!.ImagePath));
        Assert.Equal(["1, 2", "3, 4"], vm.ScheduleItems.Cast<PresentationItem>().Select(i => i.SlideNumbers));

        // A slide on its own, while the presentation keeps it; and a copy of the whole item.
        vm.SelectedScheduleItem = deck;
        vm.Preview.SelectedIndex = 1;
        vm.CopySlideCommand.Execute(null);
        Assert.Equal(["1, 2", "2", "3, 4"], vm.ScheduleItems.Cast<PresentationItem>().Select(i => i.SlideNumbers));
        vm.CopyItemCommand.Execute(null);
        Assert.Equal(["1, 2", "2", "2", "3, 4"], vm.ScheduleItems.Cast<PresentationItem>().Select(i => i.SlideNumbers));
    });

    [Fact]
    public Task Choosing_other_slides_keeps_the_live_one_on_screen() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        var deck = Deck(h);
        vm.InsertItem(deck, 0);
        vm.GoLiveCommand.Execute(null);
        vm.Live.SelectedIndex = 2;
        var live = vm.Live.CurrentSlide!.ImagePath;

        h.Dialogs.SlideshowEdit = e => e.SlidesText = "3-4";
        await vm.EditScheduleItemCommand.ExecuteAsync(null);
        Assert.Equal((0, live), (vm.Live.SelectedIndex, vm.Live.CurrentSlide!.ImagePath));
        Assert.Equal(2, vm.Preview.Slides.Count);

        h.Dialogs.SlideshowEdit = e => e.SlidesText = "1";
        await vm.EditScheduleItemCommand.ExecuteAsync(null);
        Assert.Equal(live, vm.Live.CurrentSlide!.ImagePath); // Not among the chosen ones any more, but not taken off either.
        Assert.Equal((1, 2), (vm.Live.SelectedIndex, vm.Live.Slides.Count)); // After slide 1.

        // Once another slide is shown it does not come back.
        vm.Live.MovePrevious();
        UI.Pump();
        Assert.Equal((0, 1), (vm.Live.SelectedIndex, Assert.Single(vm.Live.Slides).Number));
    });

    [Fact]
    public Task Undo_takes_back_an_edit_made_after_clearing_the_screen() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        var deck = Deck(h);
        vm.InsertItem(deck, 0);
        vm.GoLiveCommand.Execute(null);
        vm.ClearLiveCommand.Execute(null);
        h.Dialogs.SlideshowEdit = e => e.SlidesText = "3-4";
        await vm.EditScheduleItemCommand.ExecuteAsync(null);
        vm.UndoCommand.Execute(null);
        Assert.Null(deck.SlideNumbers);
        Assert.Null(vm.Live.Item);
    });

    [Fact]
    public Task An_announcement_gets_its_timing_when_added_and_edited() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        h.Dialogs.EditAnnouncement = (_, _) => new AnnouncementViewModel("News", "Coffee\n\nTea") { Timing = new SlideshowViewModel("", 12, true, slides: true) };
        await vm.AddAnnouncementCommand.ExecuteAsync(null);
        var item = Assert.IsType<TextItem>(Assert.Single(vm.ScheduleItems));
        Assert.Equal((12, true), (item.AdvanceSeconds, item.Loop));

        vm.SelectedScheduleItem = item;
        vm.GoLiveCommand.Execute(null);
        Assert.True(vm.LiveControl.IsSlideshowRunning);

        h.Dialogs.EditAnnouncement = (title, text) => new AnnouncementViewModel(title, text);
        await vm.EditScheduleItemCommand.ExecuteAsync(null);
        Assert.Equal((12, true), h.Dialogs.AnnouncementTiming);
        Assert.False(item.IsSlideshow);
        Assert.False(vm.LiveControl.IsSlideshowRunning);
        vm.UndoCommand.Execute(null);
        Assert.Equal((12, true), (item.AdvanceSeconds, item.Loop));
        Assert.True(vm.LiveControl.IsSlideshowRunning);
    });

    [Fact]
    public void The_editor_speaks_of_slides_for_a_presentation()
    {
        var vm = new SlideshowViewModel("News", 0, false, slides: true);
        Assert.Equal(("Presentation", "Next slide after", "Seconds per slide", "Start again after the last slide"), (vm.WindowTitle, vm.NextLabel, vm.SecondsLabel, vm.LoopLabel));
        Assert.Equal("The slides wait for Next, as usual.", vm.Summary);
        vm.IsTimed = true;
        Assert.Equal("Each slide shows for 8 seconds; the last one stays.", vm.Summary);
        vm.Loop = true;
        Assert.StartsWith("Each slide shows for 8 seconds; after the last one", vm.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void The_editor_says_what_will_happen()
    {
        var vm = new SlideshowViewModel("Photos", 0, false);
        Assert.False(vm.IsTimed);
        Assert.Equal(0, vm.Seconds);
        Assert.Equal(8, vm.SecondsValue);
        Assert.Equal("The pictures wait for Next, as usual.", vm.Summary);
        vm.IsTimed = true;
        Assert.Equal("Each picture shows for 8 seconds; the last one stays.", vm.Summary);
        vm.Loop = true;
        vm.SecondsValue = 99999;
        Assert.Equal(3600, vm.Seconds);
        vm.SecondsValue = null;
        Assert.Equal(1, vm.Seconds);
        Assert.StartsWith("Each picture shows for 1 seconds; after the last one", vm.Summary, StringComparison.Ordinal);
        Assert.Equal(15, new SlideshowViewModel("x", 15, true).Seconds);
    }

    [Fact]
    public Task A_slide_dragged_from_the_preview_becomes_an_item_where_it_is_dropped() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        var deck = Deck(h);
        vm.InsertItem(deck, 0);
        vm.InsertItem(new TextItem("Welcome", "Good morning"), 0);
        vm.SelectedScheduleItem = deck;
        Assert.True(vm.IsPresentationPreviewed);

        // The third slide, dropped above the first item; the presentation keeps all its slides.
        var part = Assert.IsType<PresentationItem>(vm.SlideItem(vm.Preview.Slides[2]));
        vm.InsertItem(part, 0);
        Assert.Equal(["news.pdf (slides 3)", "Welcome", "news.pdf"], vm.ScheduleItems.Select(i => i.Title));
        Assert.Same(part, vm.SelectedScheduleItem);
        Assert.Equal(deck.Pages[2], Assert.Single(vm.Preview.Slides).ImagePath);
        Assert.Null(deck.SlideNumbers);
        vm.UndoCommand.Execute(null);
        Assert.Equal(["Welcome", "news.pdf"], vm.ScheduleItems.Select(i => i.Title));

        // Slides of other items are not dragged: there is nothing to take apart.
        vm.SelectedScheduleItem = vm.ScheduleItems[0];
        Assert.False(vm.IsPresentationPreviewed);
        Assert.Null(vm.SlideItem(vm.Preview.Slides[0]));
        Assert.Null(vm.SlideItem(null));
    });

    [Fact]
    public Task A_presentation_is_kept_as_a_standard_presentation() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        var folder = h.Data.Services.Paths.PresentationsDirectory;
        Assert.False(vm.IsPresentationSelected);
        Assert.False(vm.SaveAsStandardPresentationCommand.CanExecute(null));
        await vm.SaveAsStandardPresentationCommand.ExecuteAsync(null);
        var deck = Deck(h);
        vm.InsertItem(deck, 0);
        Assert.True(vm.IsPresentationSelected);
        Assert.True(vm.SaveAsStandardPresentationCommand.CanExecute(null));

        // Without its file there is nothing to keep.
        await vm.SaveAsStandardPresentationCommand.ExecuteAsync(null);
        Assert.Contains("cannot be kept as a standard presentation", vm.StatusText, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(folder, "news.pdf")));

        // A copy goes to the folder of the media library that the Media tab shows and a portal shares.
        File.WriteAllBytes(deck.Path, [1, 2]);
        File.SetLastWriteTimeUtc(deck.Path, DateTime.UtcNow.AddDays(-30));
        await vm.SaveAsStandardPresentationCommand.ExecuteAsync(null);
        Assert.Equal([1, 2], File.ReadAllBytes(Path.Combine(folder, "news.pdf")));
        Assert.True(DateTime.UtcNow - File.GetLastWriteTimeUtc(Path.Combine(folder, "news.pdf")) < TimeSpan.FromMinutes(5));
        Assert.Contains("is a standard presentation now", vm.StatusText, StringComparison.Ordinal);
        Assert.Empty(h.Dialogs.Confirms);
        Assert.Contains(vm.MediaFolders, f => f.ToString() == "presentations");

        // A changed one takes its place, after asking.
        File.WriteAllBytes(deck.Path, [3, 4, 5]);
        h.Dialogs.ConfirmResults.Enqueue(false);
        await vm.SaveAsStandardPresentationCommand.ExecuteAsync(null);
        Assert.Equal([1, 2], File.ReadAllBytes(Path.Combine(folder, "news.pdf")));
        Assert.Equal(("Standard presentation", "Replace"), (h.Dialogs.Confirms[^1].Title, h.Dialogs.Confirms[^1].ConfirmText));
        h.Dialogs.ConfirmResults.Enqueue(true);
        await vm.SaveAsStandardPresentationCommand.ExecuteAsync(null);
        Assert.Equal([3, 4, 5], File.ReadAllBytes(Path.Combine(folder, "news.pdf")));

        // The standard presentation itself, added from the Media tab, is one already.
        vm.InsertItem(new PresentationItem(Path.Combine(folder, "news.pdf")), 0);
        await vm.SaveAsStandardPresentationCommand.ExecuteAsync(null);
        Assert.Contains("is a standard presentation already", vm.StatusText, StringComparison.Ordinal);
        Assert.Equal(2, h.Dialogs.Confirms.Count);

        // A copy that cannot be written is reported, not thrown.
        var blocked = new PresentationItem(h.Data.File("blocked.pdf"));
        File.WriteAllBytes(blocked.Path, [6]);
        Directory.CreateDirectory(Path.Combine(folder, "blocked.pdf"));
        vm.InsertItem(blocked, 0);
        await vm.SaveAsStandardPresentationCommand.ExecuteAsync(null);
        Assert.Contains("could not be kept as a standard presentation", vm.StatusText, StringComparison.Ordinal);

        // Only presentations: another item has no such choice.
        vm.InsertItem(new TextItem("Welcome", "Hello"), 0);
        Assert.False(vm.IsPresentationSelected);
        Assert.False(vm.SaveAsStandardPresentationCommand.CanExecute(null));
    });

    [Fact]
    public Task An_item_gets_a_name_of_its_own_in_the_schedule() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        Assert.False(vm.RenameItemCommand.CanExecute(null));
        var deck = Deck(h);
        vm.InsertItem(deck, 0);
        Assert.True(vm.RenameItemCommand.CanExecute(null));

        h.Dialogs.Names.Enqueue(" Sermon ");
        await vm.RenameItemCommand.ExecuteAsync(null);
        Assert.Equal(("news.pdf", "Leave the name empty to show the name of the file again."), h.Dialogs.NameQuestions[^1]);
        Assert.Equal("Sermon", vm.ScheduleItems[0].Title);
        Assert.Same(deck, vm.SelectedScheduleItem);
        Assert.True(vm.Document.IsModified);

        // A slide taken out of it says which slide of the file it is.
        vm.Preview.SelectedIndex = 1;
        vm.CopySlideCommand.Execute(null);
        Assert.Equal(["Sermon", "news.pdf (slides 2)"], vm.ScheduleItems.Select(i => i.Title));
        vm.UndoCommand.Execute(null);

        vm.UndoCommand.Execute(null);
        Assert.Equal("news.pdf", vm.ScheduleItems[0].Title);
        vm.RedoCommand.Execute(null);
        Assert.Equal("Sermon", vm.ScheduleItems[0].Title);

        // Cancel and the same name change nothing; an empty name gives the file's name back.
        vm.SelectedScheduleItem = deck;
        await vm.RenameItemCommand.ExecuteAsync(null);
        h.Dialogs.Names.Enqueue("Sermon");
        await vm.RenameItemCommand.ExecuteAsync(null);
        Assert.Equal(("Sermon", "Edit “news.pdf”"), (deck.Title, vm.Document.UndoDescription));
        h.Dialogs.Names.Enqueue(string.Empty);
        await vm.RenameItemCommand.ExecuteAsync(null);
        Assert.Equal(("news.pdf", (string?)null), (deck.Title, deck.OwnName));

        // An announcement is renamed too, but keeps its name when none is given; a song is called what it is.
        var text = new TextItem("Welcome", "Good morning");
        vm.InsertItem(text, 0);
        h.Dialogs.Names.Enqueue("  ");
        await vm.RenameItemCommand.ExecuteAsync(null);
        Assert.Equal(("Welcome", (string?)null), (text.Title, h.Dialogs.NameQuestions[^1].Hint));
        h.Dialogs.Names.Enqueue("Notices");
        await vm.RenameItemCommand.ExecuteAsync(null);
        Assert.Equal("Notices", vm.ScheduleItems[0].Title);
        vm.InsertItem(new SongItem(new Cantibeam.Core.Songs.Song { Title = "Amazing Grace", Lyrics = "Amazing grace" }), 0);
        Assert.False(vm.RenameItemCommand.CanExecute(null));
    });

    [Fact]
    public Task A_slide_of_a_presentation_gets_a_name_shown_in_the_preview_and_live() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        Assert.False(vm.RenameSlideCommand.CanExecute(null));
        var deck = Deck(h);
        vm.InsertItem(deck, 0);
        vm.SelectedScheduleItem = deck;
        vm.GoLiveCommand.Execute(null);
        vm.SelectedScheduleItem = deck;
        vm.Preview.SelectedIndex = 1;
        Assert.True(vm.RenameSlideCommand.CanExecute(null));

        h.Dialogs.Names.Enqueue(" Welcome ");
        await vm.RenameSlideCommand.ExecuteAsync(null);
        Assert.Equal(("Slide 2", "Leave the name empty to show the number of the slide again."), h.Dialogs.NameQuestions[^1]);
        Assert.Equal(["Slide 1", "Welcome", "Slide 3", "Slide 4"], vm.Preview.Slides.Select(s => s.Label));
        Assert.Equal(["Slide 1", "Welcome", "Slide 3", "Slide 4"], vm.Live.Slides.Select(s => s.Label));
        Assert.Equal(1, vm.Preview.SelectedIndex);
        Assert.True(vm.Document.IsModified);

        // The slide keeps its name in an item of its own.
        vm.CopySlideCommand.Execute(null);
        Assert.Equal("Welcome", Assert.Single(vm.ScheduleItems[1].BuildSlides(new SlideOptions())).Label);
        vm.UndoCommand.Execute(null);

        vm.UndoCommand.Execute(null);
        Assert.Equal("Slide 2", vm.Preview.Slides[1].Label);
        vm.RedoCommand.Execute(null);
        Assert.Equal("Welcome", vm.Live.Slides[1].Label);

        // Cancel and the same name change nothing; an empty name gives the number back.
        var steps = vm.Document.UndoDescription;
        vm.Preview.SelectedIndex = 1;
        await vm.RenameSlideCommand.ExecuteAsync(null);
        h.Dialogs.Names.Enqueue("Welcome");
        await vm.RenameSlideCommand.ExecuteAsync(null);
        Assert.Equal(("Welcome", "Welcome"), (h.Dialogs.NameQuestions[^1].Name, deck.SlideName(2)));
        Assert.Equal(steps, vm.Document.UndoDescription);
        h.Dialogs.Names.Enqueue(string.Empty);
        await vm.RenameSlideCommand.ExecuteAsync(null);
        Assert.Empty(deck.SlideNames);
        Assert.Equal("Slide 2", vm.Preview.Slides[1].Label);

        // The slides of other items have no names to change.
        vm.InsertItem(new TextItem("Welcome", "Good morning"), 0);
        Assert.False(vm.RenameSlideCommand.CanExecute(null));
        await vm.RenameSlideCommand.ExecuteAsync(null);
    });
}
