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
}
