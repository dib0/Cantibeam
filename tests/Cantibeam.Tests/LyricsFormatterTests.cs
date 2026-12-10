using Cantibeam.Core.Lyrics;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;

namespace Cantibeam.Tests;

public class LyricsFormatterTests
{
    private static string L(params string[] lines) => string.Join('\n', lines);

    private static readonly string Messy = L(
        "Amazing Grace", "", "", "Verse 1", "Amazing grace", "how sweet the sound", "", "that saved a wretch", "like me",
        "I once was lost", "", "  ", "Chorus", "My chains are gone", "I've been set free", "My God, my Saviour", "");

    [Fact]
    public void Blocks_of_two_lines_with_sections_starting_a_new_block()
    {
        Assert.Equal(
            L("Amazing Grace", "", "Verse 1", "Amazing grace", "how sweet the sound", "", "that saved a wretch", "like me", "",
              "I once was lost", "", "Chorus", "My chains are gone", "I've been set free", "", "My God, my Saviour"),
            LyricsFormatter.Reformat(Messy, 2, firstLineIsTitle: false));
    }

    [Fact]
    public void The_title_line_stays_on_its_own()
    {
        Assert.Equal(
            L("Amazing Grace", "", "Verse 1", "Amazing grace", "how sweet the sound", "that saved a wretch", "", "like me", "I once was lost",
              "", "Chorus", "My chains are gone", "I've been set free", "My God, my Saviour"),
            LyricsFormatter.Reformat(Messy, 3, firstLineIsTitle: true));
        // Without a title line, the first block simply takes the first lines.
        Assert.Equal(
            L("Amazing Grace", "We sing", "", "Then more"),
            LyricsFormatter.Reformat(L("Amazing Grace", "", "We sing", "Then more"), 2, firstLineIsTitle: false));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    public void Any_block_size(int lines)
    {
        var input = string.Join("\r\n", "Verse 1", "one", "two", "", "three", "four", "five");
        var expected = lines == 4
            ? L("Verse 1", "one", "two", "three", "four", "", "five")
            : L("Verse 1", "one", "two", "three", "four", "five");
        Assert.Equal(expected, LyricsFormatter.Reformat(input, lines, firstLineIsTitle: true));
    }

    [Fact]
    public void Chord_lines_stay_with_their_lyric_line_and_do_not_count()
    {
        Assert.Equal(
            L("G", "Title", "", "Verse 1", "G     C", "Amazing grace", "how sweet", "", "D", "the sound", "Em"),
            LyricsFormatter.Reformat(L("G", "Title", "Verse 1", "G     C", "Amazing grace", "how sweet", "", "D", "the sound", "Em"), 2, firstLineIsTitle: true));
        // A chord line left before a section title stays in the block before it.
        Assert.Equal(
            L("Verse 1", "one", "Am", "", "Chorus", "two"),
            LyricsFormatter.Reformat(L("Verse 1", "one", "Am", "Chorus", "two"), 2, firstLineIsTitle: false));
    }

    [Fact]
    public void Edge_cases()
    {
        Assert.Equal(string.Empty, LyricsFormatter.Reformat(null, 2, firstLineIsTitle: true));
        Assert.Equal("  ", LyricsFormatter.Reformat("  ", 2, firstLineIsTitle: true));
        Assert.Equal(L("Verse 1", "one"), LyricsFormatter.Reformat(L("", "Verse 1", "one"), 2, firstLineIsTitle: true));
        // An empty line meant to stay inside a slide is kept and counts as a line.
        var nbsp = ((char)0xA0).ToString();
        Assert.Equal(L("one", nbsp, "", "two"), LyricsFormatter.Reformat(L("one", nbsp, "two"), 2, firstLineIsTitle: false));
        Assert.Throws<ArgumentOutOfRangeException>(() => LyricsFormatter.Reformat("one", 0, firstLineIsTitle: false));
        Assert.Throws<ArgumentOutOfRangeException>(() => LyricsFormatter.Reformat("one", 11, firstLineIsTitle: false));
    }

    [Fact]
    public void A_reformatted_song_keeps_its_sequence_translation_and_section_jumps()
    {
        var song = new Song
        {
            Title = "Grace",
            Lyrics = LyricsFormatter.Reformat(L("Verse 1", "one", "two", "three", "four", "Chorus", "five", "six", "seven", "Verse 2", "eight"), 2, firstLineIsTitle: false),
            Sequence = "V1 C V2 C",
            Translations = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["NL"] = LyricsFormatter.Reformat(L("Vers 1", "een", "twee", "drie", "vier", "Chorus", "vijf", "zes", "zeven", "Vers 2", "acht"), 2, firstLineIsTitle: false),
            },
        };
        var slides = new SongItem(song) { Translation = "NL" }.BuildSlides(new SlideOptions { MaxLinesPerSlide = 4 });
        Assert.Equal(
            ["Verse 1 (1/2)", "Verse 1 (2/2)", "Chorus (1/2)", "Chorus (2/2)", "Verse 2", "Chorus (1/2)", "Chorus (2/2)"],
            slides.Select(s => s.Label));
        Assert.Equal(["one", "two", "three", "four", "five", "six", "seven", "eight", "five", "six", "seven"], slides.SelectMany(s => s.Lines));
        Assert.Equal(["een", "twee", "drie", "vier", "vijf", "zes", "zeven", "acht", "vijf", "zes", "zeven"], slides.SelectMany(s => s.TranslationLines));
        Assert.Equal(2, SectionJump.Find(slides, "C", 0));
        Assert.Equal(5, SectionJump.Find(slides, "C", 2));
        Assert.Equal(0, SectionJump.Find(slides, "V1", 0));
    }

    [Fact]
    public void Untitled_blocks_before_any_title_keep_part_labels()
    {
        var slides = new SongItem(new Song { Title = "S", Lyrics = L("one", "", "two", "", "Chorus", "three", "", "four") }).BuildSlides(new SlideOptions());
        Assert.Equal(["Part 1", "Part 2", "Chorus (1/2)", "Chorus (2/2)"], slides.Select(s => s.Label));
    }
}
