using System.Text.Json.Nodes;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Themes;

namespace Cantibeam.Tests;

public sealed class DesignItemTests
{
    [Fact]
    public void Slides_come_back_with_their_pictures_mapped()
    {
        var item = new DesignItem("Own",
        [
            new DesignPage(
            [
                new DesignElement(DesignKind.Text) { Text = "Below", Y = 60, FontFamily = "Arial", FontSize = 44.5, Bold = true, Italic = true, Align = TextAlign.Right, Color = new ThemeColor(1, 2, 3), Fill = new ThemeColor(4, 5, 6, 7) },
                new DesignElement(DesignKind.Text) { Text = "Above\r\nsecond", Y = 5 },
                new DesignElement(DesignKind.Picture) { Path = "c:/a.png", FileName = "holiday.png" },
                new DesignElement(DesignKind.Line) { LineWidth = 4 },
            ])
            { Background = new ThemeColor(9, 8, 7) },
            new DesignPage([]),
        ]) { AdvanceSeconds = 5, Loop = true };
        Assert.Equal(["c:/a.png"], item.Files);
        Assert.Equal("holiday.png", item.NameOf("c:/a.png"));
        Assert.Null(item.NameOf("c:/b.png"));
        var slides = item.BuildSlides(new SlideOptions());
        Assert.Equal(["Above", "second", "Below"], slides[0].Lines);
        Assert.Equal("Slide 2", slides[1].Label);

        var loaded = Assert.IsType<DesignItem>(ScheduleItemTypes.Load(ScheduleItemTypes.Save(item, p => "media/" + Path.GetFileName(p)), p => "x/" + p));
        Assert.Equal(("Own", 5, true), (loaded.Title, loaded.AdvanceSeconds, loaded.Loop));
        Assert.Equal(2, loaded.Pages.Count);
        Assert.Equal(item.Pages[0].Background, loaded.Pages[0].Background);
        Assert.Null(loaded.Pages[1].Background);
        Assert.Equal(item.Pages[0].Elements[0], loaded.Pages[0].Elements[0]);
        Assert.Equal("x/media/a.png", loaded.Pages[0].Elements[2].Path);
        Assert.Equal(item.Pages[0].Elements[3], loaded.Pages[0].Elements[3]);
    }

    [Fact]
    public void A_song_keeps_its_sheet_music_in_the_file_while_it_shows()
    {
        var song = new SongItem(new Core.Songs.Song { Title = "Psalm 42", Lyrics = "Verse 1\nWords" }) { SheetMusic = "c:/p.pdf", ShowSheetMusic = true };
        Assert.Equal(["c:/p.pdf"], song.Files);
        Assert.Equal("Preparing the slides...", song.BuildSlides(new SlideOptions())[0].Lines[1]);
        song.SheetPages = ["1.png", "2.png"];
        Assert.Equal(["1.png", "2.png"], song.BuildSlides(new SlideOptions()).Select(s => s.ImagePath));
        var loaded = Assert.IsType<SongItem>(ScheduleItemTypes.Load(ScheduleItemTypes.Save(song, p => "media/p.pdf"), p => "x/" + p));
        Assert.Equal(("x/media/p.pdf", true), (loaded.SheetMusic, loaded.ShowSheetMusic));
        song.ShowSheetMusic = false;
        Assert.Empty(song.Files);
        Assert.False(Assert.IsType<SongItem>(ScheduleItemTypes.Load(ScheduleItemTypes.Save(song, p => p), p => p)).ShowSheetMusic);
    }

    [Fact]
    public void Odd_values_in_a_file_are_made_usable()
    {
        var o = JsonNode.Parse("""{"type":"design","pages":[{"elements":[{"kind":"Rectangle","x":-5,"y":"?","width":500,"height":0,"line":1e9},{"kind":"Hologram"},{"kind":"7"},3]},5]}""")!.AsObject();
        var item = Assert.IsType<DesignItem>(ScheduleItemTypes.Load(o, p => p));
        var element = Assert.Single(Assert.Single(item.Pages).Elements);
        Assert.Equal((0, 35, 100, DesignElement.MinSize, 60), (element.X, element.Y, element.Width, element.Height, element.LineWidth));
        Assert.Null(ScheduleItemTypes.Load(JsonNode.Parse("""{"type":"design","pages":[]}""")!.AsObject(), p => p));
    }
}
