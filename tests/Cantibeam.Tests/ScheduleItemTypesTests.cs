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
            new TextItem("Welcome", "Good morning"),
            new CountdownItem("Start", new CountdownSpec { Duration = TimeSpan.FromMinutes(5), Text = "In {time}" }),
        ];
        Assert.Equal(Enum.GetValues<ScheduleItemKind>().Length, items.Select(i => i.Kind).Distinct().Count());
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
            Assert.Contains("{\"type\":\"countdown\",\"theme\":\"Dark Countdown\",\"title\":\"Start\",\"seconds\":300,\"text\":\"In {time}\",\"finishedText\":\"\"}", json, StringComparison.Ordinal);
        }

        var loaded = await ScheduleFile.LoadAsync(path, Path.Combine(_dir, "media"), TestContext.Current.CancellationToken);
        Assert.Equal(items.Select(i => (i.Kind, i.Title, i.ThemeName)), loaded.Items.Select(i => (i.Kind, i.Title, i.ThemeName)));
        Assert.Equal("Amazing Grace", ((SongItem)loaded.Items[0]).Song.Title);
        Assert.Equal("For God so loved the world", Assert.Single(((BiblePassageItem)loaded.Items[1]).Verses).Text);
        Assert.Equal(["p.png", "p.png"], ((ImageGroupItem)loaded.Items[3]).FileNames);
        Assert.Equal(TimeSpan.FromMinutes(5), ((CountdownItem)loaded.Items[8]).Spec.Duration);
    }
}
