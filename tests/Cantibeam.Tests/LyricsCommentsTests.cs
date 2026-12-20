using Cantibeam.Core.Lyrics;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;

namespace Cantibeam.Tests;

/// <summary>Comments such as {repeat twice} in lyrics: for the operator, never on the slides.</summary>
public sealed class LyricsCommentsTests
{
    private static IReadOnlyList<Slide> Slides(string lyrics, int maxLines = 0, string sequence = "") =>
        new SongItem(new Song { Title = "T", Lyrics = lyrics, Sequence = sequence }).BuildSlides(new SlideOptions { MaxLinesPerSlide = maxLines });

    [Fact]
    public void A_comment_becomes_a_note_of_its_slide()
    {
        var slides = Slides("Verse 1 {only the piano}\nAmazing {slowly} grace{!}\n{comment: breathe here}\nHow sweet\n\nChorus\nMy chains {are}\nare gone\n{repeat  twice}");
        Assert.Equal(["Verse 1", "Chorus"], slides.Select(s => s.Label));
        Assert.Equal(["Amazing grace", "How sweet"], slides[0].Lines);
        Assert.Equal("only the piano\nslowly\n!\nbreathe here", slides[0].Notes);
        Assert.Equal(["My chains", "are gone"], slides[1].Lines);
        Assert.Equal("are\nrepeat twice", slides[1].Notes);
        Assert.Contains("repeat twice", slides[1].ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Tags_fields_and_titles_in_braces_are_no_comments()
    {
        var slides = Slides("{Verse 1}\n{b}Holy{/b} {color:red}fire{/color} at {clock}\n\n{Bridge: softly}\nLa {} la {");
        Assert.Equal("{b}Holy{/b} {color:red}fire{/color} at {clock}", Assert.Single(slides[0].Lines));
        Assert.Equal("{Verse 1} (1/2)", slides[0].Label);
        Assert.Equal(string.Empty, slides[0].Notes);
        Assert.Equal(("Bridge: softly", "La {} la {"), (slides[1].Notes, slides[1].Lines[0]));
    }

    [Fact]
    public void A_comment_in_a_block_of_its_own_makes_no_empty_slide()
    {
        var slides = Slides("{wait for the band}\n\nVerse 1\nOne\n\n{the chorus\nby the choir}\nChorus\nTwo\n\n{end softly}");
        Assert.Equal(["One", "Two"], slides.Select(s => Assert.Single(s.Lines)));
        Assert.Equal(["wait for the band", "the chorus by the choir\nend softly"], slides.Select(s => s.Notes));
        Assert.Empty(Slides("{nothing else}"));

        // It goes along when the sequence shows its section again.
        Assert.Equal(["the chorus", "", "the chorus"], Slides("Verse 1\nOne\n\nChorus\n{the chorus}\nTwo", sequence: "C V1 C").Select(s => s.Notes));
    }

    [Fact]
    public void Chords_and_translations_stay_with_their_lines_and_comments_with_their_part()
    {
        var song = new Song { Title = "T", Lyrics = "Verse 1\nG   C {capo 2}\nOne\n{second}\nTwo\nD\nThree\nFour {last}", Translations = { ["nl"] = "Vers 1\nEen\nTwee {niet tonen}\nDrie\nVier" } };
        var slides = new SongItem(song) { Translation = "nl" }.BuildSlides(new SlideOptions { MaxLinesPerSlide = 2 });
        Assert.Equal(["One", "Two"], slides[0].Lines);
        Assert.Equal("G   C", slides[0].ChordLines[0]);
        Assert.Equal(["Een", "Twee"], slides[0].TranslationLines);
        Assert.Equal("capo 2\nsecond", slides[0].Notes);
        Assert.Equal(["D", ""], slides[1].ChordLines);
        Assert.Equal("last", slides[1].Notes);
    }

    [Fact]
    public void Sheets_exports_and_announcements()
    {
        var song = new Song { Title = "T", Lyrics = "Verse 1\n{softly}\nG\nOne {slow}\n\n{end}" };
        var sheet = SongSheet.Create(song);
        Assert.Equal(("G", "One"), (Assert.Single(Assert.Single(sheet.Sections).Lines).Chords, sheet.Sections[0].Lines[0].Lyrics));
        Assert.DoesNotContain("slow", SongExport.ToChordPro(song), StringComparison.Ordinal);

        // In an announcement braces are just text.
        Assert.Equal("Room {2}", Assert.Single(new TextItem("A", "Room {2}").BuildSlides(new SlideOptions())).Lines[0]);
        Assert.Equal("a\nb", LyricsComments.Remove("a {x}\n{y}\nb"));
        Assert.Equal("a\r\nb", LyricsComments.Remove("a\r\nb"));
    }

    [Fact]
    public void Laying_out_again_does_not_count_comments_and_keeps_them_in_place()
    {
        Assert.Equal("Verse 1\nOne\n{x}\nTwo\n\nThree\nFour\n{repeat}\n\n{soft}\nChorus\nFive",
            LyricsFormatter.Reformat("Verse 1\nOne\n{x}\nTwo\nThree\nFour\n{repeat}\n\n{soft}\nChorus\nFive", 2, false));
        Assert.Equal("Chorus {all voices sing loudly}\nOne\n\nG   C {capo 2 from here on}\nTwo",
            LyricsFormatter.Reformat("Chorus {all voices sing loudly}\nOne\nG   C {capo 2 from here on}\nTwo", 1, false));
        Assert.Equal("One\n\n{the chorus by the choir}\nTwo", LyricsFormatter.Reformat("One\n{the chorus\nby the choir}\nTwo", 1, false));
        Assert.Equal("{first}\nTitle\n\nOne\nTwo", LyricsFormatter.Reformat("{first}\nTitle\nOne\n\nTwo", 2, true));
    }
}
