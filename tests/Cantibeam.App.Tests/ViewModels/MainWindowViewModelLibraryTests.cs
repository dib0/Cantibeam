using Cantibeam.App.ViewModels;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;

namespace Cantibeam.App.Tests.ViewModels;

public sealed class MainWindowViewModelLibraryTests
{
    [Fact]
    public Task Starts_with_an_empty_untitled_schedule() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        Assert.Equal("Cantibeam - Untitled schedule", vm.WindowTitle);
        Assert.True(vm.IsScheduleEmpty);
        Assert.Equal("Nothing live", vm.LiveControl.LiveStatus);
        Assert.False(vm.SaveScheduleCommand.CanExecute(null));
        Assert.False(vm.AddSelectedSongCommand.CanExecute(null));
        Assert.Same(h.Data.Services, vm.Services);
        Assert.Equal(h.Settings.FadeMilliseconds, vm.FadeMilliseconds);
        Assert.Equal(h.Settings.MinFontSize, vm.MinFontSize);
        Assert.Equal(h.Settings.MaxFontSize, vm.MaxFontSize);
        Assert.Equal(h.Settings.StageShowChords, vm.StageShowChords);
        Assert.Equal(h.Settings.LogoSizePercent, vm.LogoSizePercent);
        Assert.Null(vm.LogoPath);
        Assert.Equal(h.Data.Paths.MediaDirectory, vm.MediaDirectory);
    });

    [Fact]
    public Task Initialising_counts_songs_and_loads_Bibles() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        await h.Data.AddSongAsync("Only song");
        TestFiles.Bible(Path.Combine(h.Data.Paths.BiblesDirectory, "test.xml"));
        await File.WriteAllTextAsync(Path.Combine(h.Data.Paths.BiblesDirectory, "broken.xml"), "<not closed", TestContext.Current.CancellationToken);

        await h.Vm.InitialiseAsync();

        Assert.Equal("Songs: 1, Bibles: 1 (Bible files that could not be read: 1)", h.Vm.StatusText);
        Assert.Equal("Test Bible", h.Vm.Bible.SelectedBible?.Name);
        Assert.Single(h.Vm.Library.Results);
        Assert.Equal(string.Empty, h.Vm.RemoteStatus);
    });

    [Fact]
    public Task A_library_song_is_added_after_the_selected_item() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        await h.AddSongToScheduleAsync("First");
        await h.AddSongToScheduleAsync("Second");
        vm.SelectedScheduleItem = vm.ScheduleItems[0];
        await h.AddSongToScheduleAsync("Third");

        Assert.Equal(["First", "Third", "Second"], vm.ScheduleItems.Select(i => i.Title));
        Assert.Equal("Third", vm.SelectedScheduleItem?.Title);
        Assert.Equal("Cantibeam - Untitled schedule *", vm.WindowTitle);
        Assert.False(vm.IsScheduleEmpty);
        Assert.True(vm.SaveScheduleCommand.CanExecute(null));

        // The preview shows the selected item's slides with its theme.
        Assert.Same(vm.SelectedScheduleItem, vm.Preview.Item);
        Assert.Equal(["Verse 1", "Chorus"], vm.Preview.Slides.Select(s => s.Label));
        Assert.NotNull(vm.Preview.Theme);
    });

    [Fact]
    public Task A_new_song_starts_with_the_search_text_and_is_saved() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        h.Vm.Library.SearchText = "  Brand new  ";
        h.Dialogs.EditSong = song => new Song { Title = song.Title + " song", Lyrics = "Verse 1\nWords" };

        await h.Vm.NewSongCommand.ExecuteAsync(null);

        Assert.Equal("Brand new", h.Dialogs.EditedSongs.Single().Title);
        Assert.Equal("Saved “Brand new song”.", h.Vm.StatusText);
        Assert.Equal(1, await h.Data.Services.Songs.CountAsync(TestContext.Current.CancellationToken));

        // Cancelling the editor saves nothing.
        h.Dialogs.EditSong = _ => null;
        await h.Vm.NewSongCommand.ExecuteAsync(null);
        Assert.Equal(1, await h.Data.Services.Songs.CountAsync(TestContext.Current.CancellationToken));
    });

    [Fact]
    public Task Editing_a_library_song_updates_it_in_the_schedule_preview_and_live() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        await h.AddSongToScheduleAsync("Grace");
        vm.GoLiveCommand.Execute(null);
        h.Dialogs.EditSong = song =>
        {
            var edited = song.Clone();
            edited.Lyrics = "Verse 1\nNew words\n\nVerse 2\nMore\n\nBridge\nEnd";
            return edited;
        };

        Assert.True(vm.EditSelectedSongCommand.CanExecute(null));
        await vm.EditSelectedSongCommand.ExecuteAsync(null);

        Assert.Equal("Saved “Grace”.", vm.StatusText);
        Assert.Equal(["Verse 1", "Verse 2", "Bridge"], vm.Preview.Slides.Select(s => s.Label));
        Assert.Equal(3, vm.Live.Slides.Count);
        Assert.Equal("New words", ((SongItem)vm.ScheduleItems[0]).Song.Lyrics.Split('\n')[1]);
    });

    [Fact]
    public Task Editing_a_schedule_song_from_another_computer_saves_it_as_a_new_song() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        var local = await h.Data.AddSongAsync("Local song");

        // A schedule song with the id of an unrelated song here.
        var foreign = new SongItem(new Song { Id = local.Id, Title = "Foreign song", Lyrics = "Verse 1\nAbroad" });
        vm.InsertItem(foreign, 0);
        h.Dialogs.EditInLibrary = true;
        h.Dialogs.EditSong = song => song;

        Assert.True(vm.EditScheduleItemCommand.CanExecute(null));
        await vm.EditScheduleItemCommand.ExecuteAsync(null);

        Assert.Equal([false], h.Dialogs.ScheduleSongsInLibrary);
        var all = await h.Data.Services.Songs.GetAllSummariesAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["Foreign song", "Local song"], all.Select(s => s.Title).Order());
        Assert.Equal("Local song", (await h.Data.Services.Songs.GetAsync(local.Id, TestContext.Current.CancellationToken))?.Title);
        Assert.NotEqual(local.Id, ((SongItem)vm.ScheduleItems[0]).Song.Id);

        // The same song from this library is edited in place.
        var mine = new SongItem(local.Clone());
        vm.InsertItem(mine, 1);
        h.Dialogs.EditSong = song =>
        {
            var s = song.Clone();
            s.Author = "Me";
            return s;
        };
        await vm.EditScheduleItemCommand.ExecuteAsync(null);
        Assert.Equal([false, true], h.Dialogs.ScheduleSongsInLibrary);
        Assert.Equal("Me", (await h.Data.Services.Songs.GetAsync(local.Id, TestContext.Current.CancellationToken))?.Author);
    });

    private static Func<Song, Song?> WithLyrics(string lyrics) => song =>
    {
        var edited = song.Clone();
        edited.Lyrics = lyrics;
        return edited;
    };

    [Fact]
    public Task Editing_a_schedule_song_changes_this_schedule_only() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        var ct = TestContext.Current.CancellationToken;
        var grace = await h.AddSongToScheduleAsync("Grace");
        var item = (SongItem)vm.ScheduleItems[0];
        var again = new SongItem(item.Song.Clone());
        vm.InsertItem(again, 1);
        vm.SelectedScheduleItem = item;
        vm.GoLiveCommand.Execute(null);
        var original = item.Song.Lyrics;

        h.Dialogs.EditSong = WithLyrics("Verse 1\nFor this service");
        await vm.EditScheduleItemCommand.ExecuteAsync(null);

        Assert.Equal("“Grace” is changed in this schedule only.", vm.StatusText);
        Assert.Equal("Verse 1\nFor this service", item.Song.Lyrics);
        Assert.Equal("For this service", vm.Preview.Slides.Single().PreviewText);
        Assert.Equal("For this service", vm.Live.Slides.Single().PreviewText);
        Assert.Equal(original, again.Song.Lyrics);
        Assert.Equal(original, (await h.Data.Services.Songs.GetAsync(grace.Id, ct))!.Lyrics);
        Assert.EndsWith(" *", vm.WindowTitle, StringComparison.Ordinal);

        // The next edit goes on from the schedule's words, not the library's.
        h.Dialogs.EditSong = _ => null;
        await vm.EditScheduleItemCommand.ExecuteAsync(null);
        Assert.Equal("Verse 1\nFor this service", h.Dialogs.EditedSongs[^1].Lyrics);

        // An edit in the library leaves the words of this service alone; the unchanged copy follows.
        await h.SelectLibrarySongAsync("Grace");
        h.Dialogs.EditSong = WithLyrics("Verse 1\nCorrected");
        await vm.EditSelectedSongCommand.ExecuteAsync(null);
        Assert.Equal("Saved “Grace”. The schedule keeps its own version of this song.", vm.StatusText);
        Assert.Equal("Verse 1\nFor this service", item.Song.Lyrics);
        Assert.Equal("Verse 1\nCorrected", again.Song.Lyrics);

        vm.UndoCommand.Execute(null);
        Assert.Equal(original, item.Song.Lyrics);
        vm.RedoCommand.Execute(null);
        Assert.Equal("Verse 1\nFor this service", item.Song.Lyrics);
    });

    [Fact]
    public Task A_schedule_song_is_changed_in_the_library_too_when_asked() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        var ct = TestContext.Current.CancellationToken;
        var grace = await h.AddSongToScheduleAsync("Grace");
        var item = (SongItem)vm.ScheduleItems[0];
        var again = new SongItem(item.Song.Clone());
        vm.InsertItem(again, 1);
        vm.SelectedScheduleItem = item;

        h.Dialogs.EditInLibrary = true;
        h.Dialogs.EditSong = WithLyrics("Verse 1\nBoth");
        await vm.EditScheduleItemCommand.ExecuteAsync(null);
        Assert.Equal("Saved “Grace”.", vm.StatusText);
        Assert.Empty(h.Dialogs.Confirms);
        Assert.Equal("Verse 1\nBoth", item.Song.Lyrics);
        Assert.Equal("Verse 1\nBoth", again.Song.Lyrics);
        Assert.Equal("Verse 1\nBoth", (await h.Data.Services.Songs.GetAsync(grace.Id, ct))!.Lyrics);

        // The library was corrected in the meantime: it is replaced only after a question.
        var corrected = (await h.Data.Services.Songs.GetAsync(grace.Id, ct))!;
        corrected.Lyrics = "Verse 1\nCorrected";
        await h.Data.Services.Songs.SaveAsync(corrected, ct);
        h.Dialogs.EditSong = WithLyrics("Verse 1\nMine");
        h.Dialogs.ConfirmResults.Enqueue(false);
        await vm.EditScheduleItemCommand.ExecuteAsync(null);
        Assert.Equal("Change the library", h.Dialogs.Confirms.Single().Title);
        Assert.Equal("Verse 1\nMine", item.Song.Lyrics);
        Assert.Equal("Verse 1\nCorrected", (await h.Data.Services.Songs.GetAsync(grace.Id, ct))!.Lyrics);

        h.Dialogs.ConfirmResults.Enqueue(true);
        await vm.EditScheduleItemCommand.ExecuteAsync(null);
        Assert.Equal("Verse 1\nMine", (await h.Data.Services.Songs.GetAsync(grace.Id, ct))!.Lyrics);
        Assert.Equal(1, await h.Data.Services.Songs.CountAsync(ct));
    });

    [Fact]
    public Task A_schedule_song_with_a_new_title_is_still_the_library_song() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        var ct = TestContext.Current.CancellationToken;
        var grace = await h.AddSongToScheduleAsync("Grace");
        h.Dialogs.EditSong = song =>
        {
            var edited = song.Clone();
            edited.Title = "Grace (short)";
            return edited;
        };
        await vm.EditScheduleItemCommand.ExecuteAsync(null);
        Assert.Equal("Grace (short)", vm.ScheduleItems[0].Title);

        h.Dialogs.EditInLibrary = true;
        h.Dialogs.ConfirmResults.Enqueue(true);
        await vm.EditScheduleItemCommand.ExecuteAsync(null);
        Assert.Equal([true, true], h.Dialogs.ScheduleSongsInLibrary);
        Assert.Equal("Grace (short)", (await h.Data.Services.Songs.GetAsync(grace.Id, ct))!.Title);
        Assert.Equal(1, await h.Data.Services.Songs.CountAsync(ct));
    });

    [Fact]
    public Task Announcements_and_countdowns_are_added_and_edited() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        h.Dialogs.EditAnnouncement = (title, text) => new AnnouncementViewModel("  ", "Coffee\n\nTea");
        await vm.AddAnnouncementCommand.ExecuteAsync(null);
        var text = Assert.IsType<TextItem>(vm.SelectedScheduleItem);
        Assert.Equal("Announcement", text.Title);
        Assert.Equal(2, vm.Preview.Slides.Count);

        vm.GoLiveCommand.Execute(null);
        h.Dialogs.EditAnnouncement = (title, body) => new AnnouncementViewModel(" Notices ", body + "\n\nCake");
        await vm.EditScheduleItemCommand.ExecuteAsync(null);
        Assert.Equal("Notices", text.Title);
        Assert.Equal(3, vm.Preview.Slides.Count);
        Assert.Equal(3, vm.Live.Slides.Count);

        h.Dialogs.EditAnnouncement = (_, _) => new AnnouncementViewModel(string.Empty, "Only");
        await vm.EditScheduleItemCommand.ExecuteAsync(null);
        Assert.Equal("Announcement", text.Title);

        h.Dialogs.EditCountdown = (title, spec) =>
        {
            Assert.Equal("The service starts in {time}", spec.Text);
            return new CountdownViewModel("Soon", spec with { Duration = TimeSpan.FromMinutes(3) });
        };
        await vm.AddCountdownCommand.ExecuteAsync(null);
        var countdown = Assert.IsType<CountdownItem>(vm.SelectedScheduleItem);
        Assert.Equal("Soon", countdown.Title);
        Assert.Equal(TimeSpan.FromMinutes(3), countdown.Spec.Duration);

        h.Dialogs.EditCountdown = (title, spec) => new CountdownViewModel(title + "!", spec with { Duration = TimeSpan.FromMinutes(7) });
        await vm.EditScheduleItemCommand.ExecuteAsync(null);
        Assert.Equal("Soon!", countdown.Title);
        Assert.Equal(TimeSpan.FromMinutes(7), countdown.Spec.Duration);

        // Cancelled dialogs change nothing; pictures cannot be edited.
        h.Dialogs.EditCountdown = (_, _) => null;
        await vm.EditScheduleItemCommand.ExecuteAsync(null);
        Assert.Equal("Soon!", countdown.Title);
        h.Dialogs.EditAnnouncement = (_, _) => null;
        await vm.AddAnnouncementCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.ScheduleItems.Count);
        vm.InsertItem(new ImageItem("x.png"), 0);
        Assert.False(vm.EditScheduleItemCommand.CanExecute(null));
    });

    [Fact]
    public Task A_library_song_is_deleted_only_after_confirming() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        await h.Data.AddSongAsync("Doomed");
        await h.SelectLibrarySongAsync("Doomed");

        h.Dialogs.ConfirmResults.Enqueue(false);
        await h.Vm.DeleteSelectedSongCommand.ExecuteAsync(null);
        Assert.Equal(1, await h.Data.Services.Songs.CountAsync(TestContext.Current.CancellationToken));

        h.Dialogs.ConfirmResults.Enqueue(true);
        await h.Vm.DeleteSelectedSongCommand.ExecuteAsync(null);
        Assert.Equal(0, await h.Data.Services.Songs.CountAsync(TestContext.Current.CancellationToken));
        Assert.Equal("Deleted “Doomed”.", h.Vm.StatusText);
        Assert.Equal("Delete “Doomed” from the library? This cannot be undone.", h.Dialogs.Confirms[^1].Message);
    });

    [Fact]
    public Task Song_sheets_are_saved_as_a_web_page_and_opened() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        Assert.False(vm.PrintScheduleSongsCommand.CanExecute(null));
        await h.AddSongToScheduleAsync("Grace: a/b", "Verse 1\nG\nAmazing grace");
        Assert.True(vm.PrintScheduleSongsCommand.CanExecute(null));

        var path = h.Data.File("sheet.html");
        h.Dialogs.SaveFileResults.Enqueue(path);
        await vm.PrintSelectedSongCommand.ExecuteAsync(null);

        Assert.Equal("Grace_ a_b.html", h.Dialogs.SaveSuggestions[^1]);
        Assert.Contains("Amazing grace", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Equal([path], h.Dialogs.OpenedExternally);
        Assert.Equal("Saved sheet.html.", vm.StatusText);

        // The schedule's songs together, named after today.
        h.Dialogs.SaveFileResults.Enqueue(h.Data.File("all.html"));
        await vm.PrintScheduleSongsCommand.ExecuteAsync(null);
        Assert.StartsWith("Songs ", h.Dialogs.SaveSuggestions[^1], StringComparison.Ordinal);
        Assert.True(File.Exists(h.Data.File("all.html")));

        // A folder that does not exist: the user is told.
        h.Dialogs.SaveFileResults.Enqueue(Path.Combine(h.Data.Root, "missing", "x.html"));
        await vm.PrintSelectedSongCommand.ExecuteAsync(null);
        Assert.Equal("Could not save the song sheet", h.Dialogs.Messages.Single().Title);

        // Cancelled at either question: nothing is written.
        h.Dialogs.SongSheet = _ => null;
        await vm.PrintSelectedSongCommand.ExecuteAsync(null);
        h.Dialogs.SongSheet = songs => new SongSheetViewModel(songs);
        await vm.PrintSelectedSongCommand.ExecuteAsync(null);
        Assert.Equal(2, h.Dialogs.OpenedExternally.Count);
    });

    [Fact]
    public Task A_read_only_target_for_a_song_sheet_is_reported() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        await h.Data.AddSongAsync("Grace");
        await h.SelectLibrarySongAsync("Grace");

        // A folder where the file should be: writing fails with access denied (Windows) or as an I/O error.
        var target = h.Data.File("folder.html");
        Directory.CreateDirectory(target);
        h.Dialogs.SaveFileResults.Enqueue(target);
        await h.Vm.PrintSelectedSongCommand.ExecuteAsync(null);
        Assert.Equal("Could not save the song sheet", h.Dialogs.Messages.Single().Title);
        Assert.Empty(h.Dialogs.OpenedExternally);
    });

    [Fact]
    public Task Bible_passages_media_and_notices_are_added() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        TestFiles.Bible(Path.Combine(h.Data.Paths.BiblesDirectory, "test.xml"));
        await vm.InitialiseAsync();
        Assert.False(vm.AddPassageCommand.CanExecute(null));
        Assert.Null(vm.PassageItem());
        vm.Bible.SecondBible = vm.Bible.SecondBibles[1];
        await vm.SecondBibleSaved;
        Assert.Equal("Test Bible", h.Settings.SecondBible);

        // With another Bible beside it, the passage is added and dragged with both translations.
        TestFiles.Bible(Path.Combine(h.Data.Paths.BiblesDirectory, "other.xml"), "Other Bible");
        await vm.InitialiseAsync();
        vm.Bible.SelectedBible = vm.Bible.Bibles.Single(b => b.Name == "Other Bible");
        vm.Bible.ReferenceText = "John 3:16";
        vm.AddPassageCommand.Execute(null);
        Assert.Equal("John 3:16 (Other Bible / Test Bible)", vm.SelectedScheduleItem!.Title);
        Assert.True(((BiblePassageItem)vm.PassageItem()!).HasSecond);
        vm.RemoveFromScheduleCommand.Execute(null);
        Assert.Empty(vm.ScheduleItems);
        vm.Bible.SelectedBible = vm.Bible.Bibles.Single(b => b.Name == "Test Bible");
        vm.Bible.SecondBible = vm.Bible.SecondBibles[0];
        await vm.SecondBibleSaved;
        Assert.Null(h.Settings.SecondBible);
        vm.Bible.ReferenceText = "John 3:16-18";
        Assert.True(vm.AddPassageCommand.CanExecute(null));
        vm.AddPassageCommand.Execute(null);
        Assert.IsType<BiblePassageItem>(vm.SelectedScheduleItem);
        Assert.IsType<BiblePassageItem>(vm.PassageItem());

        h.Dialogs.OpenFilesResults.Enqueue(["b.png", "a.jpg"]);
        await vm.AddImagesCommand.ExecuteAsync(null);
        h.Dialogs.OpenFilesResults.Enqueue(["z.png", "y.png"]);
        await vm.AddImageGroupCommand.ExecuteAsync(null);
        h.Dialogs.OpenFilesResults.Enqueue([]);
        await vm.AddImageGroupCommand.ExecuteAsync(null);
        h.Dialogs.OpenFilesResults.Enqueue(["clip.mp4"]);
        await vm.AddVideoCommand.ExecuteAsync(null);
        h.Dialogs.OpenFilesResults.Enqueue(["song.mp3"]);
        await vm.AddAudioCommand.ExecuteAsync(null);

        Assert.Equal(
            [ScheduleItemKind.BiblePassage, ScheduleItemKind.Image, ScheduleItemKind.Image, ScheduleItemKind.ImageGroup, ScheduleItemKind.Video, ScheduleItemKind.Audio],
            vm.ScheduleItems.Select(i => i.Kind));
        Assert.Equal(["y.png", "z.png"], ((ImageGroupItem)vm.ScheduleItems[3]).Paths);
        Assert.Equal("Images", h.Dialogs.FileRequests[0].Filters[0].Name);

        await vm.ShowNoticesCommand.ExecuteAsync(null);
        Assert.Same(vm.Notices, h.Dialogs.NoticesShown);
    });

    [Fact]
    public Task The_media_folder_lists_pictures_videos_music_and_presentations() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        var media = h.Data.Paths.MediaDirectory;
        Directory.CreateDirectory(Path.Combine(media, "quelea"));
        // A copy unpacked from a schedule by an earlier version (named by its content hash) is left out;
        // the same name in a subfolder is the user's own.
        var hash = new string('a', 64);
        foreach (var name in (string[])["images/b.PNG", "videos/a.mp4", "quelea/hymn.mp3", "quelea/deck.pdf", "notes.txt", hash + ".png"])
        {
            var path = Path.Combine(media, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, "x", TestContext.Current.CancellationToken);
        }

        await vm.RefreshMediaCommand.ExecuteAsync(null);
        Assert.Equal(["b.PNG", "deck.pdf", "hymn.mp3", "a.mp4"], vm.MediaFiles.Select(f => f.Name));
        Assert.Equal([ScheduleItemKind.Image, ScheduleItemKind.Presentation, ScheduleItemKind.Audio, ScheduleItemKind.Video], vm.MediaFiles.Select(f => f.Kind));
        Assert.Equal("images", vm.MediaFiles[0].Folder);

        vm.AddMediaFile(vm.MediaFiles[0]);
        vm.AddMediaFile(new MediaFile("notes.txt", "notes.txt", ".", ScheduleItemKind.Text));
        Assert.Single(vm.ScheduleItems);
        Assert.IsType<ImageItem>(vm.SelectedScheduleItem);
        Assert.True(vm.MediaFiles[0].IsPicture);

        // One folder at a time, and a search on the name.
        Assert.Equal(["All folders", "images", "quelea", "videos"], vm.MediaFolders.Select(f => f.ToString()));
        vm.SelectedMediaFolder = vm.MediaFolders[2];
        Assert.Equal(["deck.pdf", "hymn.mp3"], vm.MediaFiles.Select(f => f.Name));
        vm.MediaSearch = "HYM";
        Assert.Equal(["hymn.mp3"], vm.MediaFiles.Select(f => f.Name));
        await vm.RefreshMediaCommand.ExecuteAsync(null); // the chosen folder is kept
        Assert.Equal("quelea", vm.SelectedMediaFolder!.Folder);
        Assert.Single(vm.MediaFiles);
        vm.MediaSearch = string.Empty;
        vm.SelectedMediaFolder = vm.MediaFolders[0];
        Assert.Equal(4, vm.MediaFiles.Count);

        // Shown live at once, after the selected item; a file that is no media does nothing.
        vm.AddMediaToScheduleCommand.Execute(vm.MediaFiles[1]);
        vm.AddMediaToScheduleCommand.Execute(null);
        Assert.Equal(2, vm.ScheduleItems.Count);
        vm.ShowMediaLiveCommand.Execute(vm.MediaFiles[0]);
        Assert.Equal(3, vm.ScheduleItems.Count);
        Assert.Same(vm.ScheduleItems[2], vm.Live.Item);
        vm.ShowMediaLiveCommand.Execute(null);
        Assert.Equal(3, vm.ScheduleItems.Count);
        await File.WriteAllTextAsync(Path.Combine(media, "Main.png"), "x", TestContext.Current.CancellationToken);
        await vm.RefreshMediaCommand.ExecuteAsync(null);
        Assert.Contains(vm.MediaFolders, f => f.ToString() == "Main folder");

        Directory.Delete(media, recursive: true);
        await vm.RefreshMediaCommand.ExecuteAsync(null);
        Assert.Empty(vm.MediaFiles);
    });

    [Theory]
    [InlineData("a.JPG", typeof(ImageItem))]
    [InlineData("a.webm", typeof(VideoItem))]
    [InlineData("a.flac", typeof(AudioItem))]
    [InlineData("a.pptx", typeof(PresentationItem))]
    [InlineData("a.docx", null)]
    public void Files_map_to_schedule_items(string file, Type? type) =>
        Assert.Equal(type, MainWindowViewModel.ItemForFile(file)?.GetType());

    [Fact]
    public Task Dragged_songs_and_drops_land_where_they_are_dropped() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        var song = await h.Data.AddSongAsync("Dragged");
        await vm.Library.RefreshAsync();
        var item = await vm.SongItemAsync(vm.Library.Results.Single());
        Assert.Equal("Dragged", item?.Title);
        Assert.Null(await vm.SongItemAsync(new Core.Storage.SongSummary(song.Id + 100, "gone", string.Empty)));

        var a = new TextItem("A", "a");
        var b = new TextItem("B", "b");
        var c = new TextItem("C", "c");
        vm.InsertItem(a, 0);
        vm.InsertItem(b, 99);
        vm.InsertItem(c, -3);
        Assert.Equal(["C", "A", "B"], vm.ScheduleItems.Select(i => i.Title));

        vm.MoveItemBefore(c, 3);
        Assert.Equal(["A", "B", "C"], vm.ScheduleItems.Select(i => i.Title));
        vm.MoveItemBefore(c, 0);
        Assert.Equal(["C", "A", "B"], vm.ScheduleItems.Select(i => i.Title));
        vm.MoveItemBefore(c, 1); // Dropped on itself.
        Assert.Equal(["C", "A", "B"], vm.ScheduleItems.Select(i => i.Title));
        vm.MoveItemBefore(new TextItem("D", "d"), 0);
        Assert.Equal(3, vm.ScheduleItems.Count);
        Assert.Same(c, vm.SelectedScheduleItem);
    });
}
