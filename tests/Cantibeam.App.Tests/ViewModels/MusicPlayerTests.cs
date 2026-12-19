using Avalonia.Controls;
using Cantibeam.App.Controls;
using Cantibeam.App.Services;
using Cantibeam.App.Tests.Controls;
using Cantibeam.App.ViewModels;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Settings;

namespace Cantibeam.App.Tests.ViewModels;

public class MusicPlayerTests
{
    private static void SkipWithoutVlc() =>
        Assert.SkipUnless(OperatingSystem.IsWindows(), "VLC ships with Cantibeam only on Windows; elsewhere it comes from the system.");

    private static string[] Sounds(TestData data, int count, double seconds) =>
        [.. Enumerable.Range(1, count).Select(i => TestFiles.Wav(data.File($"song{i}.wav"), TimeSpan.FromSeconds(seconds)))];

    [Fact]
    public Task Lists_are_made_filled_and_deleted() => UI.Run(async () =>
    {
        var settings = new AppSettings();
        var saves = 0;
        using var music = new MusicPlayer(settings, () => Task.FromResult(saves++));
        Assert.False(music.Play());
        Assert.Equal("The music is off.", music.Status);
        await music.AddFilesAsync(["a.mp3", "b.mp3", "a.mp3"]);
        Assert.Equal("Music", music.SelectedList);
        Assert.Equal(["a", "b"], music.Tracks.Select(t => t.Name));

        music.NewListName = " music ";
        Assert.False(music.AddListCommand.CanExecute(null)); // That name is taken.
        music.NewListName = "Before";
        await music.AddListCommand.ExecuteAsync(null);
        Assert.Equal(["Music", "Before"], settings.MusicLists.Select(l => l.Name));
        Assert.Empty(music.Tracks);
        music.SelectedList = "Music";
        await music.RemoveTrackCommand.ExecuteAsync(music.Tracks[0]);
        Assert.Equal(["b.mp3"], settings.MusicLists[0].Files);
        await music.DeleteListCommand.ExecuteAsync(null);
        Assert.Equal("Before", music.SelectedList);
        Assert.Equal(["Before"], settings.MusicLists.Select(l => l.Name));
        Assert.Equal(4, saves);
    });

    [Fact]
    public Task Music_plays_on_to_the_next_file_and_over_a_missing_one() => UI.Run(async () =>
    {
        SkipWithoutVlc();
        using var data = await TestData.CreateAsync();
        var files = Sounds(data, 2, 0.6);
        var settings = new AppSettings { MusicLists = [new MusicList { Name = "Before", Files = [files[0], data.File("gone.mp3"), files[1]] }] };
        using var music = new MusicPlayer(settings, () => Task.CompletedTask);
        var problems = new List<string>();
        music.Problem += problems.Add;
        Assert.False(music.Play("Other"));
        Assert.Equal("There is no music list “Other” on this computer.", Assert.Single(problems));

        Assert.True(music.Play("before"));
        Assert.True(music.IsOn);
        Assert.Equal("Before: song1", music.Status);
        Assert.True(music.Tracks[0].IsCurrent);
        await UI.WaitFor(() => music.CurrentFile == files[1], 20000, "the second file");
        await UI.WaitFor(() => music.CurrentFile == files[0], 20000, "the first file again");
        music.PreviousCommand.Execute(null);
        Assert.Equal(files[1], music.CurrentFile);
        music.PlayTrack(music.Tracks[0]);
        Assert.Equal(files[0], music.CurrentFile);
        music.ToggleCommand.Execute(null);
        Assert.False(music.IsOn);
        Assert.DoesNotContain(music.Tracks, t => t.IsCurrent);

        music.Playback.Volume = 35;
        Assert.Equal(35, settings.MusicVolume);

        // Nothing there can play: it stops and says why.
        settings.MusicLists[0].Files = [data.File("gone.mp3")];
        Assert.False(music.Play());
        Assert.Contains("gone.mp3", problems[^1], StringComparison.Ordinal);
        Assert.False(music.IsOn);
    });

    [Fact]
    public Task Shuffled_music_never_plays_the_same_file_twice_in_a_row() => UI.Run(async () =>
    {
        SkipWithoutVlc();
        using var data = await TestData.CreateAsync();
        var files = Sounds(data, 3, 5);
        var settings = new AppSettings { MusicLists = [new MusicList { Name = "L", Files = [.. files] }] };
        using var music = new MusicPlayer(settings, () => Task.CompletedTask, max => max - 1) { IsShuffled = true };
        music.Play();
        Assert.Equal(files[2], music.CurrentFile);
        music.NextCommand.Execute(null);
        Assert.Equal(files[1], music.CurrentFile);
        music.NextCommand.Execute(null);
        Assert.Equal(files[0], music.CurrentFile);
    });

    [Fact]
    public Task Music_waits_while_a_sound_of_the_schedule_is_live() => UI.Run(async () =>
    {
        SkipWithoutVlc();
        using var h = await MainHarness.CreateAsync();
        var files = Sounds(h.Data, 2, 30);
        h.Settings.MediaFadeOutMilliseconds = 0;
        h.Dialogs.OpenFilesResults.Enqueue([files[0]]);
        await h.Vm.AddMusicCommand.ExecuteAsync(null);
        h.Vm.RunCommand(new RemoteCommand("music"));
        await UI.WaitFor(() => h.Vm.Music.Playback.IsPlaying, 20000, "the music");
        h.Vm.InsertItem(new AudioItem(files[1]), 0);
        h.Vm.InsertItem(new TextItem("Welcome", "Hello") { Actions = [StreamDeckKey.Parse("music-stop")] }, 1);
        h.Vm.SelectedScheduleItem = h.Vm.ScheduleItems[0];
        h.Vm.GoLiveCommand.Execute(null);
        await UI.WaitFor(() => !h.Vm.Music.Playback.IsPlaying, 20000, "the music to wait");
        Assert.True(h.Vm.Music.IsOn);

        // Started meanwhile: only when the sound is over.
        h.Vm.RunCommand(new RemoteCommand("music-play", Text: "Music"));
        Assert.Null(h.Vm.Music.Playback.CurrentPath);
        h.Vm.LiveControl.Clear(remember: false);
        await UI.WaitFor(() => h.Vm.Music.Playback.IsPlaying, 20000, "the music to go on");
        h.Vm.RunCommand(new RemoteCommand("music-next"));
        Assert.True(h.Vm.Music.IsOn);

        h.Vm.SelectedScheduleItem = h.Vm.ScheduleItems[1];
        h.Vm.GoLiveCommand.Execute(null);
        Assert.False(h.Vm.Music.IsOn);
    });

    [Fact]
    public Task A_web_item_is_added_edited_and_undone() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        await h.Vm.AddWebCommand.ExecuteAsync(null); // Cancel
        Assert.Empty(h.Vm.ScheduleItems);
        h.Dialogs.WebEdit = e =>
        {
            Assert.False(e.IsValid);
            Assert.StartsWith("Type a web address", e.Hint, StringComparison.Ordinal);
            e.Address = "rtsp://10.0.0.1/s";
            Assert.StartsWith("A stream", e.Hint, StringComparison.Ordinal);
            e.Address = "church.org";
            Assert.StartsWith("A web page", e.Hint, StringComparison.Ordinal);
        };
        await h.Vm.AddWebCommand.ExecuteAsync(null);
        var item = Assert.IsType<WebItem>(Assert.Single(h.Vm.ScheduleItems));
        Assert.Equal(("church.org", "https://church.org"), (item.Name, item.Address));

        h.Vm.SelectedScheduleItem = item;
        h.Dialogs.WebEdit = e => (e.Title, e.Address) = ("Site", "https://x.org/a");
        await h.Vm.EditScheduleItemCommand.ExecuteAsync(null);
        Assert.Equal(("Site", "https://x.org/a"), (item.Name, item.Address));
        h.Vm.Document.Undo();
        Assert.Equal("https://church.org", item.Address);
    });

    [Fact]
    public Task The_web_page_is_there_only_while_it_is_live_and_hides_for_black() => UI.Run(() =>
    {
        var made = new List<string>();
        var real = WebPageView.CreateBrowser;
        WebPageView.CreateBrowser = address =>
        {
            made.Add(address);
            return new Border();
        };
        try
        {
            var view = new WebPageView { Address = "https://x.org/" };
            Assert.Empty(made); // Not on a screen yet.
            using (new Render(view))
            {
                Assert.True(view.Child!.IsVisible);
                view.IsCovered = true;
                Assert.False(view.Child.IsVisible);
                view.Address = "https://y.org/";
                Assert.False(view.Child.IsVisible);
                view.IsCovered = false;
                Assert.True(view.Child.IsVisible);
                view.Address = null;
                Assert.Null(view.Child);
                view.Address = "https://z.org/";
            }

            UI.Pump();
            Assert.Null(view.Child);
            Assert.Equal(["https://x.org/", "https://y.org/", "https://z.org/"], made);
        }
        finally
        {
            WebPageView.CreateBrowser = real;
        }

        Assert.Contains("/embed/abcdefghijk?autoplay=1", WebPageView.YouTubePage("abcdefghijk"), StringComparison.Ordinal);
    });
}
