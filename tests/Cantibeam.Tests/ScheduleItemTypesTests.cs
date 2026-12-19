using System.IO.Compression;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;

namespace Cantibeam.Tests;

/// <summary>The one place that lists the kinds of schedule items.</summary>
public sealed class ScheduleItemTypesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-types-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Every_kind_is_registered_once()
    {
        Assert.Equal(Enum.GetValues<ScheduleItemKind>().Order(), ScheduleItemTypes.All.Select(t => t.Kind).Order());
        Assert.Equal(ScheduleItemTypes.All.Count, ScheduleItemTypes.All.Select(t => t.Id).Distinct().Count());
        Assert.All(ScheduleItemTypes.All, t =>
        {
            Assert.True(t.ItemClass.IsSubclassOf(typeof(ScheduleItem)));
            Assert.NotEmpty(t.DisplayName());
            Assert.StartsWith("Icon.", t.Icon, StringComparison.Ordinal);
            Assert.Equal(t.FromFile is not null, t.Extensions.Count > 0);
        });
    }

    [Theory]
    [InlineData("a.JPG", ScheduleItemKind.Image)]
    [InlineData("b.mp4", ScheduleItemKind.Video)]
    [InlineData("c.flac", ScheduleItemKind.Audio)]
    [InlineData("d.pptx", ScheduleItemKind.Presentation)]
    [InlineData("e.pdf", ScheduleItemKind.Presentation)]
    public void Files_make_the_item_for_their_kind(string file, ScheduleItemKind kind)
    {
        Assert.Equal(kind, ScheduleItemTypes.ForFile(file)?.Kind);
        var item = ScheduleItemTypes.ItemForFile(file);
        Assert.Equal(kind, item?.Kind);
        Assert.Equal([file], item!.Files);
    }

    [Theory]
    [InlineData("notes.txt")]
    [InlineData("noextension")]
    public void Other_files_make_no_item(string file) => Assert.Null(ScheduleItemTypes.ItemForFile(file));

    [Fact]
    public async Task Every_kind_comes_back_from_a_schedule_file()
    {
        var picture = Path.Combine(_dir, "p.png");
        await File.WriteAllBytesAsync(picture, [1, 2, 3], TestContext.Current.CancellationToken);
        var song = new Song { Title = "Amazing Grace", Lyrics = "Verse 1\nAmazing grace" };
        ScheduleItem[] items =
        [
            new SongItem(song),
            new BiblePassageItem("John 3:16", "KJV", [new PassageVerse(3, 16, "For God so loved the world")]),
            new ImageItem(picture),
            new ImageGroupItem("Holiday", [picture, picture]),
            new VideoItem(Path.Combine(_dir, "v.mp4")),
            new AudioItem(Path.Combine(_dir, "a.mp3")),
            new PresentationItem(Path.Combine(_dir, "s.pdf")),
            new TextItem("Welcome", "Good morning") { Heading = "Youth weekend", Link = "https://example.org" },
            new CountdownItem("Start", new CountdownSpec { Duration = TimeSpan.FromMinutes(5), Text = "In {time}" }),
            new WebItem("Stream", "https://example.org/live.m3u8"),
            new DesignItem("Own", [new DesignPage([new DesignElement(DesignKind.Picture) { Path = picture, FileName = "p.png" }])]),
            new OverviewItem("Today"),
            new OverviewItem("Liedbord") { IsHymnBoard = true },
        ];
        Assert.Equal(Enum.GetValues<ScheduleItemKind>().Length, items.Select(i => i.Kind).Distinct().Count());
        Assert.False(((OverviewItem)items[^2]).IsHymnBoard);
        var schedule = new Schedule();
        foreach (var item in items)
        {
            item.ThemeName = "Dark " + item.Kind;
            schedule.Items.Add(item);
        }

        var path = Path.Combine(_dir, "all" + ScheduleFile.Extension);
        await ScheduleFile.SaveAsync(schedule, path, embedMedia: true, TestContext.Current.CancellationToken);

        // Stored by the names older versions read.
        using (var zip = ZipFile.OpenRead(path))
        using (var reader = new StreamReader(zip.GetEntry("schedule.json")!.Open()))
        {
            var json = await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
            Assert.StartsWith("{\"version\":1,\"items\":[{\"type\":\"song\",\"theme\":\"Dark Song\",\"song\":{", json, StringComparison.Ordinal);
            Assert.Contains("{\"type\":\"overview\",\"theme\":\"Dark Overview\",\"title\":\"Today\"}", json, StringComparison.Ordinal);
            Assert.Contains("{\"type\":\"overview\",\"theme\":\"Dark Overview\",\"title\":\"Liedbord\",\"hymnBoard\":true}", json, StringComparison.Ordinal);
            Assert.Contains("{\"type\":\"countdown\",\"theme\":\"Dark Countdown\",\"title\":\"Start\",\"seconds\":300,\"text\":\"In {time}\",\"finishedText\":\"\"}", json, StringComparison.Ordinal);
        }

        var loaded = await ScheduleFile.LoadAsync(path, Path.Combine(_dir, "media"), TestContext.Current.CancellationToken);
        Assert.Equal(items.Select(i => (i.Kind, i.Title, i.ThemeName)), loaded.Items.Select(i => (i.Kind, i.Title, i.ThemeName)));
        Assert.Equal("Amazing Grace", ((SongItem)loaded.Items[0]).Song.Title);
        Assert.Equal("For God so loved the world", Assert.Single(((BiblePassageItem)loaded.Items[1]).Verses).Text);
        Assert.Equal(["p.png", "p.png"], ((ImageGroupItem)loaded.Items[3]).FileNames);
        Assert.Equal(TimeSpan.FromMinutes(5), ((CountdownItem)loaded.Items[8]).Spec.Duration);
        Assert.Equal([false, true], loaded.Items.OfType<OverviewItem>().Select(o => o.IsHymnBoard));
        Assert.Null(((TextItem)loaded.Items[7]).BackgroundPath);
        Assert.Equal(("Youth weekend", "https://example.org"), (((TextItem)loaded.Items[7]).Heading, ((TextItem)loaded.Items[7]).Link));
        Assert.Empty(loaded.Items[7].Files);
    }

    [Fact]
    public async Task An_announcement_background_is_embedded_and_comes_back_under_its_name()
    {
        var picture = Path.Combine(_dir, "sunrise.png");
        await File.WriteAllBytesAsync(picture, [1, 2, 3], TestContext.Current.CancellationToken);
        var schedule = new Schedule();
        schedule.Items.Add(new TextItem("Welcome", "Good morning") { BackgroundPath = picture, BackgroundName = "sunrise.png" });
        schedule.Items.Add(new TextItem("Clip", "Loop") { BackgroundPath = Path.Combine(_dir, "waves.mp4") });
        var path = Path.Combine(_dir, "backgrounds" + ScheduleFile.Extension);
        await ScheduleFile.SaveAsync(schedule, path, embedMedia: true, TestContext.Current.CancellationToken);

        var loaded = await ScheduleFile.LoadAsync(path, Path.Combine(_dir, "media"), TestContext.Current.CancellationToken);
        var welcome = Assert.IsType<TextItem>(loaded.Items[0]);
        Assert.NotEqual(picture, welcome.BackgroundPath);
        Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(welcome.BackgroundPath!, TestContext.Current.CancellationToken));
        Assert.Equal("sunrise.png", welcome.BackgroundName);
        Assert.Equal([welcome.BackgroundPath!], welcome.Files);
        Assert.False(welcome.HasVideoBackground);

        // A file that was not there is not embedded: the item keeps the path, named after the file.
        var clip = Assert.IsType<TextItem>(loaded.Items[1]);
        Assert.Equal(Path.Combine(_dir, "waves.mp4"), clip.BackgroundPath);
        Assert.Equal("waves.mp4", clip.BackgroundName);
        Assert.True(clip.HasVideoBackground);
    }

    [Fact]
    public void An_announcement_background_replaces_the_theme_background_only()
    {
        var theme = Cantibeam.Core.Themes.Theme.Default with { Name = "Blue", BackgroundKind = Cantibeam.Core.Themes.BackgroundKind.Color };
        var text = new TextItem("Welcome", "Good morning");
        Assert.Same(theme, text.WithBackground(theme));

        text.BackgroundPath = "sunrise.JPG";
        var withPicture = text.WithBackground(theme);
        Assert.Equal((Cantibeam.Core.Themes.BackgroundKind.Image, "sunrise.JPG", "Blue"), (withPicture.BackgroundKind, withPicture.BackgroundPath, withPicture.Name));
        Assert.Equal(theme.FontColor, withPicture.FontColor);

        text.BackgroundPath = "waves.webm";
        Assert.Equal(Cantibeam.Core.Themes.BackgroundKind.Video, text.WithBackground(theme).BackgroundKind);
        Assert.False(TextItem.IsVideo(null));
        Assert.False(TextItem.IsVideo("still.gif"));
    }

    [Fact]
    public void A_song_in_a_schedule_remembers_which_library_song_it_came_from()
    {
        var id = Guid.NewGuid();
        var song = new Song { Title = "Amazing Grace", Lyrics = "Amazing grace", SyncId = id, Translations = { ["Dutch"] = "Genade" } };
        var json = ScheduleFile.ItemsToJson([new SongItem(song), new SongItem(new Song { Title = "Local" })], p => p);
        Assert.Contains("\"syncId\"", json, StringComparison.Ordinal);
        var read = ScheduleFile.ItemsFromJson(json, p => p).Cast<SongItem>().ToList();
        Assert.Equal((id, Guid.Empty), (read[0].Song.SyncId, read[1].Song.SyncId));

        // Files from before have no link.
        Assert.Equal(Guid.Empty, ((SongItem)(ScheduleFile.ItemsFromJson(json.Replace(",\"syncId\":\"" + id + "\"", string.Empty, StringComparison.Ordinal), p => p)[0])).Song.SyncId);

        // The same words and details count as the same song, whatever the ids, theme or time.
        var copy = read[0].Song;
        copy.Id = 7;
        copy.ThemeName = "Blue";
        Assert.True(song.HasSameContent(copy));
        foreach (var change in new Action<Song>[] { s => s.Lyrics += "!", s => s.Ccli = "1", s => s.Translations["Dutch"] = "Anders", s => s.Translations["German"] = "Gnade", s => s.Translations.Clear() })
        {
            var other = ScheduleFile.ItemsFromJson(json, p => p).Cast<SongItem>().First().Song;
            change(other);
            Assert.False(song.HasSameContent(other));
        }
    }
}
