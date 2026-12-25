using Cantibeam.Core.Schedules;
using Cantibeam.Core.Themes;

namespace Cantibeam.App.Tests.ViewModels;

public sealed class MainWindowViewModelLiveTests
{
    private static async Task<MainHarness> WithAnnouncementsAsync(params string[] texts)
    {
        var h = await MainHarness.CreateAsync();
        foreach (var (text, i) in texts.Select((t, i) => (t, i)))
        {
            h.Vm.InsertItem(new TextItem($"Item {i + 1}", text), i);
        }

        h.Vm.SelectedScheduleItem = h.Vm.ScheduleItems[0];
        return h;
    }

    [Fact]
    public void Times_of_day_are_read_in_several_ways()
    {
        Assert.Equal(new TimeOnly(9, 45), Cantibeam.App.ViewModels.MainWindowViewModel.ParseTimeOfDay(" 9:45 "));
        Assert.Equal(new TimeOnly(9, 45), Cantibeam.App.ViewModels.MainWindowViewModel.ParseTimeOfDay("09.45"));
        Assert.Equal(new TimeOnly(9, 45), Cantibeam.App.ViewModels.MainWindowViewModel.ParseTimeOfDay("945"));
        Assert.Equal(new TimeOnly(18, 30), Cantibeam.App.ViewModels.MainWindowViewModel.ParseTimeOfDay("1830"));
        Assert.Null(Cantibeam.App.ViewModels.MainWindowViewModel.ParseTimeOfDay("25:00"));
        Assert.Null(Cantibeam.App.ViewModels.MainWindowViewModel.ParseTimeOfDay("soon"));
        Assert.Null(Cantibeam.App.ViewModels.MainWindowViewModel.ParseTimeOfDay(null));
    }

    [Fact]
    public Task An_item_goes_live_by_itself_at_the_set_time() => UI.Run(async () =>
    {
        using var h = await WithAnnouncementsAsync("Welcome", "First song");
        var vm = h.Vm;
        var now = DateTime.Today.AddHours(9);
        vm.SelectedScheduleItem = vm.ScheduleItems[1];

        vm.GoLiveAtTime = "nine";
        Assert.False(vm.ScheduleGoLive(now));
        Assert.StartsWith("Type the time", vm.StatusText, StringComparison.Ordinal);
        vm.GoLiveAtTime = "8:00";
        Assert.False(vm.ScheduleGoLive(now));
        Assert.Equal("08:00 has already passed today.", vm.StatusText);
        Assert.False(vm.CancelScheduledGoLiveCommand.CanExecute(null));

        vm.GoLiveAtTime = "9:45";
        Assert.True(vm.ScheduleGoLive(now));
        Assert.True(vm.HasScheduledGoLive);
        Assert.Equal("“Item 2” goes live at 09:45", vm.ScheduledGoLiveText);
        vm.SelectedScheduleItem = vm.ScheduleItems[0];
        vm.CheckScheduledGoLive(now.AddMinutes(44));
        Assert.Null(vm.Live.Item);
        vm.CheckScheduledGoLive(now.AddMinutes(45));
        Assert.Same(vm.ScheduleItems[1], vm.Live.Item);
        Assert.False(vm.HasScheduledGoLive);
        vm.CheckScheduledGoLive(now.AddMinutes(46));

        // Cancelled, or the item left the schedule: nothing happens.
        vm.SelectedScheduleItem = vm.ScheduleItems[0];
        vm.GoLiveAtTime = "10:00";
        Assert.True(vm.ScheduleGoLive(now));
        vm.CancelScheduledGoLiveCommand.Execute(null);
        Assert.False(vm.HasScheduledGoLive);
        vm.GoLiveAtTime = "10:00";
        Assert.True(vm.ScheduleGoLive(now));
        vm.ScheduleItems.RemoveAt(0);
        vm.CheckScheduledGoLive(now.AddHours(2));
        Assert.False(vm.HasScheduledGoLive);
        Assert.Same(vm.ScheduleItems[0], vm.Live.Item);
        vm.SelectedScheduleItem = null;
        Assert.False(vm.ScheduleGoLive(now));
        Assert.False(vm.GoLiveAtCommand.CanExecute(null));
    });

    [Fact]
    public Task Going_live_shows_the_preview_on_the_projector() => UI.Run(async () =>
    {
        using var h = await WithAnnouncementsAsync("Line one\n\nLine two", "Line three");
        var vm = h.Vm;
        Assert.False(vm.NextSlideCommand.CanExecute(null));
        vm.Preview.SelectedIndex = 1;
        vm.LiveControl.IsBlack = true;

        vm.GoLiveCommand.Execute(null);

        Assert.Same(vm.ScheduleItems[0], vm.Live.Item);
        Assert.Equal(1, vm.Live.SelectedIndex);
        Assert.False(vm.LiveControl.IsBlack);
        Assert.Equal(1, h.Projector.Shown);
        Assert.True(vm.IsProjectorOpen);
        Assert.NotNull(vm.LiveControl.LiveStartedAt);
        Assert.Equal("Live: Item 1  (2/2)", vm.LiveControl.LiveStatus);

        // Already open: going live again does not reopen it.
        vm.GoLiveCommand.Execute(null);
        Assert.Equal(1, h.Projector.Shown);

        vm.ClearLiveCommand.Execute(null);
        Assert.Null(vm.Live.Item);
        Assert.Null(vm.LiveControl.LiveStartedAt);
        Assert.Equal("Nothing live", vm.LiveControl.LiveStatus);
    });

    [Fact]
    public Task Next_and_previous_continue_into_neighbouring_items() => UI.Run(async () =>
    {
        using var h = await WithAnnouncementsAsync("First one\n\nFirst two", "Second one\n\nSecond two");
        var vm = h.Vm;
        vm.GoLiveCommand.Execute(null);
        vm.NextSlideCommand.Execute(null);
        Assert.Equal(1, vm.Live.SelectedIndex);

        vm.NextSlideCommand.Execute(null);
        Assert.Equal("Item 2", vm.Live.Item?.Title);
        Assert.Equal(0, vm.Live.SelectedIndex);
        Assert.Same(vm.ScheduleItems[1], vm.SelectedScheduleItem);

        // Stepping into the next item (or back) keeps a black screen black.
        vm.LiveControl.IsBlack = true;
        vm.PreviousSlideCommand.Execute(null);
        Assert.Equal("Item 1", vm.Live.Item?.Title);
        Assert.True(vm.LiveControl.IsBlack);
        vm.NextSlideCommand.Execute(null);
        Assert.Equal("Item 2", vm.Live.Item?.Title);
        Assert.True(vm.LiveControl.IsBlack);
        vm.LiveControl.IsBlack = false;

        // At the very end nothing happens.
        vm.NextSlideCommand.Execute(null);
        vm.NextSlideCommand.Execute(null);
        Assert.Equal("Item 2", vm.Live.Item?.Title);
        Assert.Equal(1, vm.Live.SelectedIndex);

        vm.PreviousSlideCommand.Execute(null);
        vm.PreviousSlideCommand.Execute(null);
        Assert.Equal("Item 1", vm.Live.Item?.Title);
        Assert.Equal(1, vm.Live.SelectedIndex);
        vm.PreviousSlideCommand.Execute(null);
        vm.PreviousSlideCommand.Execute(null);
        Assert.Equal("Item 1", vm.Live.Item?.Title);
        Assert.Equal(0, vm.Live.SelectedIndex);

        // Without advancing, the item ends where it ends.
        h.Settings.AdvanceToNextItem = false;
        vm.NextSlideCommand.Execute(null);
        vm.NextSlideCommand.Execute(null);
        Assert.Equal("Item 1", vm.Live.Item?.Title);
        vm.PreviousSlideCommand.Execute(null);
        vm.PreviousSlideCommand.Execute(null);
        Assert.Equal(0, vm.Live.SelectedIndex);
    });

    [Fact]
    public Task Black_hidden_text_and_logo_states() => UI.Run(async () =>
    {
        using var h = await WithAnnouncementsAsync("Some words");
        var vm = h.Vm;
        vm.GoLiveCommand.Execute(null);

        vm.ToggleHideTextCommand.Execute(null);
        Assert.Equal("Content hidden", vm.LiveControl.LiveStatus);
        vm.ToggleHideTextCommand.Execute(null);

        vm.ToggleBlackCommand.Execute(null);
        Assert.Equal("Screen is black", vm.LiveControl.LiveStatus);

        // The first time, the logo is chosen; a cancelled choice shows nothing.
        await vm.ToggleLogoCommand.ExecuteAsync(null);
        Assert.False(vm.LiveControl.IsLogoShown);
        Assert.True(vm.LiveControl.IsBlack);

        var logo = TestFiles.Png(h.Data.File("logo.png"));
        h.Dialogs.OpenFileResults.Enqueue(logo);
        await vm.ToggleLogoCommand.ExecuteAsync(null);
        Assert.Equal(logo, vm.LogoPath);
        Assert.True(vm.LiveControl.IsLogoShown);
        Assert.False(vm.LiveControl.IsBlack);
        Assert.Equal("Logo shown", vm.LiveControl.LiveStatus);
        Assert.Equal(logo, (await h.Data.Services.SettingsStore.LoadAsync(TestContext.Current.CancellationToken)).LogoPath);

        // Black and logo exclude each other.
        vm.ToggleBlackCommand.Execute(null);
        Assert.False(vm.LiveControl.IsLogoShown);
        await vm.ToggleLogoCommand.ExecuteAsync(null);
        Assert.True(vm.LiveControl.IsLogoShown);
        Assert.False(vm.LiveControl.IsBlack);
        await vm.ToggleLogoCommand.ExecuteAsync(null);
        Assert.False(vm.LiveControl.IsLogoShown);
        Assert.Equal(2, h.Dialogs.FileRequests.Count(r => r.Title == "Choose the logo"));
    });

    [Fact]
    public Task A_projector_that_was_turned_off_stays_off_and_shows_the_live_item_when_turned_on() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        var first = new TextItem("First", "one");
        var second = new TextItem("Second", "two");
        vm.InsertItem(second, 0);
        vm.InsertItem(first, 0);
        vm.GoLiveCommand.Execute(null);
        Assert.True(vm.IsProjectorOpen);

        // Off for PowerPoint: going live must not open the projector over it.
        vm.ToggleProjectorCommand.Execute(null);
        Assert.True(vm.IsProjectorOff);
        vm.SelectedScheduleItem = second;
        vm.GoLiveCommand.Execute(null);
        Assert.False(vm.IsProjectorOpen);
        Assert.Same(second, vm.Live.Item);
        Assert.StartsWith("The projector is off.", vm.StatusText, StringComparison.Ordinal);

        // One Esc too many at the end of the PowerPoint show: turning the projector on still shows the live item.
        vm.ClearLiveCommand.Execute(null);
        Assert.Null(vm.Live.Item);
        vm.ToggleProjectorCommand.Execute(null);
        Assert.True(vm.IsProjectorOpen);
        Assert.False(vm.IsProjectorOff);
        Assert.Same(second, vm.Live.Item);

        // Cleared while the projector showed it: that was meant, and stays cleared.
        vm.ClearLiveCommand.Execute(null);
        vm.ToggleProjectorCommand.Execute(null);
        vm.ToggleProjectorCommand.Execute(null);
        Assert.Null(vm.Live.Item);
    });

    [Fact]
    public Task The_projector_toggles_and_explains_a_screen_set_to_none() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        vm.ToggleProjectorCommand.Execute(null);
        Assert.True(vm.IsProjectorOpen);
        vm.ToggleProjectorCommand.Execute(null);
        Assert.False(vm.IsProjectorOpen);
        Assert.Equal(1, h.Projector.Hidden);

        h.Settings.ProjectorScreen = -2;
        vm.ToggleProjectorCommand.Execute(null);
        Assert.False(vm.IsProjectorOpen);
        Assert.StartsWith("The projector screen is set to None.", vm.StatusText, StringComparison.Ordinal);

        // Without a projector host (before the window attaches one) nothing happens.
        using var bare = await MainHarness.CreateAsync();
        using var composition = Cantibeam.App.Services.AppComposition.Create(bare.Data.Services, bare.Dialogs);
        var detached = composition.ViewModel;
        detached.ToggleProjectorCommand.Execute(null);
        detached.InsertItem(new TextItem("x", "y"), 0);
        detached.GoLiveCommand.Execute(null);
        Assert.False(detached.IsProjectorOpen);
    });

    [Fact]
    public Task Options_are_saved_and_applied() => UI.Run(async () =>
    {
        using var h = await WithAnnouncementsAsync("Some words");
        var vm = h.Vm;
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        h.Dialogs.Options = () =>
        {
            h.Settings.FadeMilliseconds = 900;
            h.Settings.LogoPath = Path.Combine(h.Data.Root, "gone.png");
            return true;
        };
        vm.LiveControl.IsLogoShown = true;

        await vm.ShowOptionsCommand.ExecuteAsync(null);

        Assert.Equal(900, vm.FadeMilliseconds);
        Assert.Contains(nameof(vm.FadeMilliseconds), changed);
        Assert.False(vm.LiveControl.IsLogoShown);
        Assert.Equal(1, h.Projector.ScreenSettingsApplied);
        Assert.Equal(900, (await h.Data.Services.SettingsStore.LoadAsync(TestContext.Current.CancellationToken)).FadeMilliseconds);

        // Cancelled: nothing is applied.
        h.Dialogs.Options = () => false;
        await vm.ShowOptionsCommand.ExecuteAsync(null);
        Assert.Equal(1, h.Projector.ScreenSettingsApplied);
    });

    [Fact]
    public Task Themes_imports_and_song_imports_refresh_what_they_change() => UI.Run(async () =>
    {
        using var h = await WithAnnouncementsAsync("Some words");
        var vm = h.Vm;
        await vm.ShowThemesCommand.ExecuteAsync(null);
        Assert.Equal(1, h.Dialogs.ThemesShown);

        TestFiles.Bible(Path.Combine(h.Data.Paths.BiblesDirectory, "imported.xml"), "Imported");
        await vm.ImportQueleaCommand.ExecuteAsync(null);
        Assert.Equal(1, h.Dialogs.QueleaImports);
        Assert.Equal("Imported", vm.Bible.SelectedBible?.Name);

        await vm.ImportSongsCommand.ExecuteAsync(null);
        Assert.NotEqual("Imported 1 song.", vm.StatusText);
        await h.Data.AddSongAsync("One");
        h.Dialogs.SongImportResult = 1;
        await vm.ImportSongsCommand.ExecuteAsync(null);
        Assert.Equal("Imported 1 song.", vm.StatusText);
        h.Dialogs.SongImportResult = 4;
        await vm.ImportSongsCommand.ExecuteAsync(null);
        Assert.Equal("Imported 4 songs.", vm.StatusText);
        Assert.Single(vm.Library.Results);
    });

    [Fact]
    public Task Presentations_are_prepared_in_the_background() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        var pdf = TestFiles.Pdf(h.Data.File("deck.pdf"), (400, 300), (300, 400));
        h.Dialogs.OpenFilesResults.Enqueue([pdf, h.Data.File("missing.pdf")]);
        await vm.AddPresentationCommand.ExecuteAsync(null);
        vm.SelectedScheduleItem = vm.ScheduleItems[0];
        vm.GoLiveCommand.Execute(null);
        Assert.Equal(["deck.pdf", "Preparing the slides..."], vm.Live.Slides.Single().Lines);

        var deck = (PresentationItem)vm.ScheduleItems[0];
        var missing = (PresentationItem)vm.ScheduleItems[1];
        await UI.WaitFor(() => vm.Live.Slides.Count == 2, what: "the rendered pages");
        Assert.Equal(2, deck.Pages.Count);
        Assert.Equal(2, vm.Preview.Slides.Count);
        Assert.All(vm.Live.Slides, s => Assert.True(File.Exists(s.ImagePath)));

        await UI.WaitFor(() => missing.Problem is not null);
        Assert.Equal("The file missing.pdf was not found.", missing.Problem);
        Assert.Equal("missing.pdf: The file missing.pdf was not found.", vm.StatusText);

        // A path that cannot even be looked at still ends in a message, never in "Preparing" for ever.
        vm.InsertItem(new PresentationItem("bad\0name.pdf"), 0);
        var bad = (PresentationItem)vm.ScheduleItems[0];
        await UI.WaitFor(() => bad.Problem is not null);
        Assert.Equal("The file bad name.pdf was not found.", bad.Problem);
        Assert.Contains(bad.Problem, bad.BuildSlides(h.Settings.ToSlideOptions())[0].Lines);
    });

    [Fact]
    public Task Media_slides_play_and_a_missing_file_is_reported() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        vm.InsertItem(new AudioItem(h.Data.File("gone.mp3")), 0);
        vm.GoLiveCommand.Execute(null);
        Assert.True(vm.LiveControl.IsLiveMedia);
        Assert.Equal("The file gone.mp3 was not found.", vm.StatusText);
        vm.PlayPauseCommand.Execute(null);
        vm.StopPlaybackCommand.Execute(null);
        Assert.Null(vm.LiveControl.Playback.CurrentPath);

        // A theme with a video background plays it behind text slides.
        var theme = Theme.Default with { Name = "Moving", BackgroundKind = BackgroundKind.Video, BackgroundPath = h.Data.File("waves.mp4") };
        await h.Data.Services.Songs.SaveThemeAsync(theme, TestContext.Current.CancellationToken);
        await h.Data.Services.ReloadThemesAsync(TestContext.Current.CancellationToken);
        vm.InsertItem(new TextItem("Words", "text") { ThemeName = "Moving" }, 1);
        vm.GoLiveCommand.Execute(null);
        Assert.False(vm.LiveControl.IsLiveMedia);
        Assert.Equal("The file waves.mp4 was not found.", vm.StatusText);
        Assert.Equal(theme.BackgroundPath, vm.LiveControl.BackgroundPlayback.CurrentPath);

        vm.ClearLiveCommand.Execute(null);
        Assert.Null(vm.LiveControl.BackgroundPlayback.CurrentPath);
    });

    [Fact]
    public Task A_missing_picture_is_marked_listed_and_cleared_when_it_is_back() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        var path = Path.Combine(h.Data.Root, "gone.png");
        var picture = new ImageItem(path);
        var words = new TextItem("Welcome", "Good morning");
        vm.InsertItem(words, 0);
        vm.InsertItem(picture, 1);

        Assert.Equal("The file gone.png was not found.", picture.Problem);
        Assert.Null(words.Problem);
        var entry = Assert.Single(vm.Problems.Entries);
        Assert.Same(picture, entry.Item);
        Assert.Equal("gone.png: The file gone.png was not found.", entry.Message);

        // From the list, the item is selected.
        vm.SelectedScheduleItem = words;
        vm.ShowProblemCommand.Execute(entry);
        Assert.Same(picture, vm.SelectedScheduleItem);
        vm.ShowProblemCommand.Execute(new Cantibeam.App.ViewModels.ProblemEntry(DateTime.Now, "elsewhere", null));
        Assert.Same(picture, vm.SelectedScheduleItem);

        // The file is put back: going live checks again and the mark goes.
        await File.WriteAllBytesAsync(path, [1, 2, 3], TestContext.Current.CancellationToken);
        vm.GoLiveCommand.Execute(null);
        Assert.Null(picture.Problem);
        Assert.Single(vm.Problems.Entries);
    });
}
