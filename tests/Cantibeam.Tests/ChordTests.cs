using Cantibeam.Core.Lyrics;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;

namespace Cantibeam.Tests;

public class ChordTests
{
    [Theory]
    [InlineData("G", 2, null, "A")]
    [InlineData("Am7", 3, null, "Cm7")]
    [InlineData("D/F#", 2, null, "E/G#")]
    [InlineData("Bb", 2, null, "C")]
    [InlineData("Bb", 1, null, "B")]
    [InlineData("Eb", 1, null, "E")]
    [InlineData("C", 1, null, "C#")]
    [InlineData("C", 1, true, "Db")]
    [InlineData("Am7b5", 2, null, "Bm7b5")]
    [InlineData("Cadd9", -1, null, "Badd9")]
    [InlineData("(G)", 5, null, "(C)")]
    [InlineData("H7", 1, null, "C7")]
    [InlineData("Gsus4", 12, null, "Gsus4")]
    public void Transposes_chords(string chord, int semitones, bool? flats, string expected) =>
        Assert.Equal(expected, ChordTransposer.TransposeChord(chord, semitones, flats));

    [Fact]
    public void Keeps_chords_above_their_syllables_and_makes_room_when_they_grow()
    {
        Assert.Equal("A       E/G#   F#m", ChordTransposer.TransposeLine("G       D/F#   Em", 2));
        // C -> C#: one column longer, the next chord still has a space before it.
        Assert.Equal("C# D#", ChordTransposer.TransposeLine("C D", 1));
        Assert.Equal("Am x2", ChordTransposer.TransposeLine("Gm x2", 2));
    }

    [Theory]
    [InlineData("G", 3, "Bb")]
    [InlineData("G", 2, "A")]
    [InlineData("Em", 1, "Fm")]
    [InlineData("D", -1, "Db")]
    [InlineData("E", -1, "Eb")]
    [InlineData("A", 1, "Bb")]
    [InlineData("Am", 2, "Bm")]
    [InlineData("F", 0, "F")]
    [InlineData("", 4, "")]
    public void Transposes_keys_with_conventional_spelling(string key, int semitones, string expected) =>
        Assert.Equal(expected, ChordTransposer.TransposeKey(key, semitones));

    [Fact]
    public void Song_sheet_pairs_chords_with_lyrics_and_transposes()
    {
        var song = new Song
        {
            Title = "Test",
            Key = "G",
            Lyrics = "Verse 1\nG       C\nAmazing grace\nD\n\nChorus\nOnly words",
        };

        var sheet = SongSheet.Create(song, semitones: 3);
        Assert.Equal("Bb", sheet.Key);
        Assert.True(sheet.HasChords);
        var verse = sheet.Sections[0];
        Assert.Equal("Verse 1", verse.Title);
        Assert.Equal(new SheetLine("Bb      Eb", "Amazing grace"), verse.Lines[0]);
        Assert.Equal(new SheetLine("F", string.Empty), verse.Lines[1]);
        Assert.Equal(new SheetLine(string.Empty, "Only words"), sheet.Sections[1].Lines[0]);

        var lyricsOnly = SongSheet.Create(song, includeChords: false);
        Assert.False(lyricsOnly.HasChords);
        Assert.Single(lyricsOnly.Sections[0].Lines);
        Assert.Contains("Bb      Eb\nAmazing grace", sheet.ToText().ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    [Fact]
    public void Song_slides_carry_the_chords_of_each_line_for_the_stage_view()
    {
        var song = new Song { Title = "S", Lyrics = "Verse 1\nG\nLine one\nLine two\nC  D\nLine three" };
        var slide = Assert.Single(new SongItem(song).BuildSlides(new SlideOptions()));
        Assert.Equal(["Line one", "Line two", "Line three"], slide.Lines);
        Assert.Equal(["G", string.Empty, "C  D"], slide.ChordLines);

        var plain = Assert.Single(new SongItem(new Song { Title = "P", Lyrics = "Verse 1\nNo chords" }).BuildSlides(new SlideOptions()));
        Assert.Empty(plain.ChordLines);
    }
}

public class SongSheetHtmlTests
{
    [Fact]
    public void Puts_each_chord_above_the_text_that_follows_it()
    {
        var html = new System.Text.StringBuilder();
        SongSheetHtml.AppendLine(html, new SheetLine("G     D/F#", "Amazing grace"));
        Assert.Equal(
            "<span class=\"seg\"><span class=\"chord\">G</span>Amazin</span>" +
            "<span class=\"seg\"><span class=\"chord\">D/F#</span>g grace</span>",
            html.ToString());
    }

    [Fact]
    public void Chords_past_the_end_of_the_lyric_and_before_it_keep_their_place()
    {
        var html = new System.Text.StringBuilder();
        SongSheetHtml.AppendLine(html, new SheetLine("  C      G", "Oh Lord"));
        Assert.StartsWith("<span class=\"seg\"><span class=\"chord\"></span>Oh</span>", html.ToString(), StringComparison.Ordinal);
        Assert.EndsWith("<span class=\"chord\">G</span> </span>", html.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Encodes_song_text()
    {
        var song = new Song { Title = "<script>alert(1)</script>", Author = "A & B", Lyrics = "Verse 1\n<b>bold</b>" };
        var html = SongSheetHtml.Render([SongSheet.Create(song)]);
        Assert.DoesNotContain("<script>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<b>", html, StringComparison.Ordinal);
        Assert.Contains("&lt;b&gt;bold&lt;/b&gt;", html, StringComparison.Ordinal);
        Assert.Contains("A &amp; B", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Chords_typed_inline_become_a_chord_line_above_the_words()
    {
        const string Typed = "Verse 1\n[G]Amazing [C]grace, how [G]sweet the sound\n[Chorus]\nRepeat [2x]\n[D/F#] [Em7]\nNo chords here";
        var lines = InlineChords.FromTyped(Typed).Split('\n');
        Assert.Equal(["Verse 1", "G       C          G", "Amazing grace, how sweet the sound", "[Chorus]", "Repeat [2x]", "D/F# Em7", "No chords here"], lines);

        // As written in the editor: the slides show the words only, the chords stay with them.
        var slide = new SongItem(new Song { Title = "T", Lyrics = InlineChords.FromTyped(Typed) }).BuildSlides(new SlideOptions())[0];
        Assert.DoesNotContain(slide.Lines, l => l.Contains('[', StringComparison.Ordinal) && l.Contains('G', StringComparison.Ordinal));
        Assert.Contains("Amazing grace, how sweet the sound", slide.Lines);

        Assert.Equal("Plain\r\nlyrics", InlineChords.FromTyped("Plain\r\nlyrics"));
        Assert.Equal("G\r\nWord\r\nNext", InlineChords.FromTyped("[G]Word\r\nNext"));
        Assert.Equal("Open [G bracket", InlineChords.FromTyped("Open [G bracket"));
        Assert.True(LineTypeChecker.IsChordName("F#m7"));
        Assert.False(LineTypeChecker.IsChordName("Chorus"));
        Assert.False(LineTypeChecker.IsChordName(string.Empty));
    }
}
