using Cantibeam.Core.Lyrics;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;

namespace Cantibeam.Tests;

public class LyricsTests
{
    [Theory]
    [InlineData("Verse 1", LineType.Title)]
    [InlineData("[Chorus]", LineType.Title)]
    [InlineData("Pre-Chorus", LineType.Title)]
    [InlineData("Anything //title", LineType.Title)]
    [InlineData("G   D/F#  Em7  Cadd9", LineType.Chords)]
    [InlineData("Am x2", LineType.Chords)]
    [InlineData("Amazing grace how sweet the sound", LineType.Normal)]
    [InlineData("A", LineType.Chords)]
    [InlineData("A mighty fortress", LineType.Normal)]
    [InlineData("<>", LineType.NonBreak)]
    [InlineData("Couplet 2", LineType.Title)]
    [InlineData("Refrein", LineType.Title)]
    [InlineData("Coronation day is here", LineType.Normal)]
    [InlineData("Verses of praise we bring to You", LineType.Normal)]
    [InlineData("Ending all our sorrow", LineType.Normal)]
    [InlineData("Tag along the narrow way", LineType.Normal)]
    [InlineData("Verse 1 - key of G", LineType.Title)]
    [InlineData("Bridge: softly and slowly", LineType.Title)]
    [InlineData("Intro instrumental", LineType.Title)]
    [InlineData("Chorus x2", LineType.Title)]
    [InlineData("Verse1", LineType.Title)]
    public void Classifies_lines_like_Quelea(string line, LineType expected) =>
        Assert.Equal(expected, LineTypeChecker.GetLineType(line));

    [Fact]
    public void Splits_sections_on_blank_lines_and_strips_chords()
    {
        var sections = LyricsParser.Parse("Verse 1\nG    C\nLine one\nLine two\n\n  \nChorus\nRefrain\r\n\r\nNo title here");
        Assert.Equal(3, sections.Count);
        Assert.Equal("Verse 1", sections[0].Title);
        Assert.Equal(["Line one", "Line two"], sections[0].Lines);
        Assert.Single(sections[0].ChordLines);
        Assert.Equal("Chorus", sections[1].Title);
        Assert.Equal(string.Empty, sections[2].Title);
    }

    [Fact]
    public void Applies_sequence_by_initials_and_number()
    {
        var song = new Song { Title = "S", Lyrics = "Verse 1\na\n\nVerse 2\nb\n\nChorus\nc", Sequence = "V1 C V2 C" };
        var titles = song.GetSectionsInSequence().Select(s => s.Title).ToArray();
        Assert.Equal(["Verse 1", "Chorus", "Verse 2", "Chorus"], titles);
    }

    [Fact]
    public void Long_sections_split_evenly_into_slides()
    {
        var lyrics = "Verse 1\n" + string.Join('\n', Enumerable.Range(1, 10).Select(i => $"line {i}"));
        var item = new SongItem(new Song { Title = "Long", Lyrics = lyrics });
        var slides = item.BuildSlides(new SlideOptions { MaxLinesPerSlide = 6 });
        Assert.Equal(2, slides.Count);
        Assert.Equal(5, slides[0].Lines.Count);
        Assert.Equal("Verse 1 (1/2)", slides[0].Label);
    }

    [Fact]
    public void Song_slides_carry_translation_lines()
    {
        var song = new Song { Title = "T", Lyrics = "Verse 1\nHello", Translations = { ["Nederlands"] = "Couplet 1\nHallo" } };
        var slides = new SongItem(song) { Translation = "Nederlands" }.BuildSlides(new SlideOptions());
        Assert.Equal(["Hallo"], slides[0].TranslationLines);
    }
}
