using Cantibeam.Core.Lyrics;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;
using Cantibeam.Core.Themes;

namespace Cantibeam.Tests;

/// <summary>Edge cases of song text: keys, line markers, sheets for musicians and Quelea theme strings.</summary>
public sealed class SongTextTests
{
    // ---- Keys and notes ----

    [Theory]
    [InlineData("", -1)]
    [InlineData("X", -1)]
    [InlineData("c", 0)]
    [InlineData("H", 11)]
    [InlineData("Cb", 11)]
    [InlineData("B#", 0)]
    [InlineData("F♯", 6)]
    [InlineData("E♭", 3)]
    public void Note_names_map_to_semitones(string note, int expected) =>
        Assert.Equal(expected, ChordTransposer.NoteIndex(note));

    [Theory]
    [InlineData("", 2, "")]
    [InlineData("G", 12, "G")]
    [InlineData(" x G", 2, " x G")]
    [InlineData("Cmaj7", 1, "Dbmaj7")]
    public void Keys_that_are_not_keys_stay_as_written(string key, int semitones, string expected) =>
        Assert.Equal(expected, ChordTransposer.TransposeKey(key, semitones));

    [Theory]
    [InlineData(null, false)]
    [InlineData("  ", false)]
    [InlineData("unknown", false)]
    [InlineData("F#", false)]
    [InlineData("C#m", false)]
    [InlineData("F", true)]
    [InlineData("Bb", true)]
    [InlineData("Dm", true)]
    [InlineData("Ebmaj7", true)]
    [InlineData("G", false)]
    public void Flat_keys_are_recognised(string? key, bool expected) =>
        Assert.Equal(expected, ChordTransposer.PrefersFlats(key));

    [Fact]
    public void Transposing_by_whole_octaves_changes_nothing()
    {
        Assert.Equal("Am7", ChordTransposer.TransposeChord("Am7", -12));
        Assert.Equal("G  D", ChordTransposer.TransposeLine("G  D", 24));
    }

    // ---- Line markers ----

    [Fact]
    public void Markers_force_how_a_line_is_read()
    {
        Assert.True(LineTypeChecker.IsTitle("Opening words//title"));
        Assert.True(LineTypeChecker.IsChords("Not really chords//chords"));
        Assert.False(LineTypeChecker.IsChords("G D Em//lyrics"));
        Assert.False(LineTypeChecker.IsChords("   "));
        Assert.Equal("G D Em", LineTypeChecker.StripMarkers("G D Em  //LYRICS"));
        Assert.Equal("Plain", LineTypeChecker.StripMarkers("Plain"));
    }

    [Fact]
    public void Non_breaking_lines_keep_a_blank_line_inside_a_section()
    {
        var sections = LyricsParser.Parse("Verse 1\nG\nOne\n<>\nTwo\n\n\n \n\nChorus\nThree");

        Assert.Equal(2, sections.Count);
        Assert.Equal(["One", " ", "Two"], sections[0].Lines);
        Assert.Equal("Three", Assert.Single(sections[1].Lines));
    }

    // ---- Songs ----

    [Fact]
    public void A_cloned_song_has_its_own_translations()
    {
        var song = new Song { Title = "Grace", Author = "Newton", Lyrics = "x" };
        song.Translations["Deutsch"] = "Gnade";

        var copy = song.Clone();
        copy.Translations["Nederlands"] = "Genade";
        copy.Title = "Changed";

        Assert.Equal(["Deutsch"], song.Translations.Keys);
        Assert.Equal("Grace", song.Title);
        Assert.Equal("Gnade", copy.Translations["Deutsch"]);
        Assert.Equal("Grace (Newton)", song.ToString());
        Assert.Equal("Changed", new Song { Title = "Changed" }.ToString());
    }

    // ---- Sheets ----

    [Fact]
    public void Sheets_show_key_capo_copyright_and_ccli()
    {
        var song = new Song
        {
            Title = "Holy",
            Author = "  Writer ",
            Key = "D",
            Capo = " 2 ",
            Copyright = "2020 Someone",
            Ccli = " 123 ",
            Lyrics = "Verse 1\nD\nHoly\n<>\nForever\nG\n\nTag\n\n",
        };

        var sheet = SongSheet.Create(song, semitones: 2);
        var html = SongSheetHtml.Render([sheet, SongSheet.Create(new Song { Title = "Other", Copyright = "© Already marked", Lyrics = "Words" })], "Tonight");
        var text = sheet.ToText().ReplaceLineEndings("\n");

        Assert.Equal("E", sheet.Key);
        Assert.Equal([new SheetLine("E", "Holy"), new SheetLine(string.Empty, string.Empty), new SheetLine(string.Empty, "Forever"), new SheetLine("A", string.Empty)], sheet.Sections[0].Lines);
        Assert.Equal("Tag", sheet.Sections[1].Title);
        Assert.Empty(sheet.Sections[1].Lines);
        Assert.Contains("<title>Tonight</title>", html, StringComparison.Ordinal);
        Assert.Contains("<div class=\"details\">Writer  &#183;  Key: E  &#183;  Capo: 2</div>", html, StringComparison.Ordinal);
        Assert.Contains("<div class=\"copyright\">&#169; 2020 Someone  &#183;  CCLI 123</div>", html, StringComparison.Ordinal);
        Assert.Contains("<div class=\"copyright\">&#169; Already marked</div>", html, StringComparison.Ordinal);
        Assert.Equal("Holy\n  Writer \nKey: E\n\nVerse 1\nE\nHoly\n\nForever\nA\n\nTag\n", text);
    }

    [Fact]
    public void A_single_sheet_is_titled_after_its_song()
    {
        var html = SongSheetHtml.Render([SongSheet.Create(new Song { Title = "Only", Lyrics = "Words" })]);
        Assert.Contains("<title>Only</title>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("class=\"details\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("class=\"copyright\"", html, StringComparison.Ordinal);
        Assert.Contains("<title>Song sheets</title>", SongSheetHtml.Render([]), StringComparison.Ordinal);
    }

    // ---- Quelea theme strings ----

    [Fact]
    public void Empty_or_damaged_theme_strings_fall_back_to_the_default_theme()
    {
        Assert.Equal(Theme.Default, QueleaThemeFormat.Parse(null));
        Assert.Equal(Theme.Default, QueleaThemeFormat.Parse("  "));

        var theme = QueleaThemeFormat.Parse("nonsense$:novalue$themename:Kept$themename64:!!!not base64$backgroundvideo:$textposition:42$textalignment:x$margin:99$shadowx:wide");

        Assert.Equal("Kept", theme.Name);
        Assert.Equal(BackgroundKind.Color, theme.BackgroundKind);
        Assert.Equal(TextPosition.Default, theme.Position);
        Assert.Equal(TextAlign.Center, theme.Alignment);
        Assert.Equal(30, theme.MarginPercent);
        Assert.Equal(new TextShadow().OffsetX, theme.Shadow.OffsetX);
    }

    [Fact]
    public void Video_themes_round_trip_with_resolved_paths()
    {
        var theme = Theme.Default with { Name = "Moving: $pecial", BackgroundKind = BackgroundKind.Video, BackgroundPath = "clip.mp4", StretchVideo = false };

        var text = QueleaThemeFormat.Format(theme);
        var back = QueleaThemeFormat.Parse(text, path => "/media/" + path);

        Assert.Contains("$backgroundvideo:clip.mp4$vidstretch:false", text, StringComparison.Ordinal);
        Assert.Contains("$themename64:", text, StringComparison.Ordinal);
        Assert.Equal("Moving: $pecial", back.Name);
        Assert.Equal((BackgroundKind.Video, "/media/clip.mp4", false), (back.BackgroundKind, back.BackgroundPath, back.StretchVideo));
    }

    [Fact]
    public void Theme_colours_print_as_hex_with_alpha() =>
        Assert.Equal("#0A0B0CFF", new ThemeColor(10, 11, 12).ToString());

    // ---- Slides ----

    [Fact]
    public void Slides_describe_themselves_for_screen_readers()
    {
        Assert.Equal("Verse 1: One / Two", new Slide { Label = "Verse 1", Lines = ["One", "Two"] }.ToString());
        Assert.Equal("One", new Slide { Label = string.Empty, Lines = ["One"] }.ToString());
        Assert.Equal("picture.png", new Slide { Label = "picture.png" }.ToString());
        Assert.Equal("song.mp3", new Slide { Label = "x", AudioPath = "song.mp3" }.MediaPath);
    }
}
