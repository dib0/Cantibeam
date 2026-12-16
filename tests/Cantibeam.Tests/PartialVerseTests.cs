using Cantibeam.Core.Bible;
using Cantibeam.Core.Schedules;

namespace Cantibeam.Tests;

/// <summary>Parts of verses ("John 3:16a") and the font size range of Bible text.</summary>
public sealed class PartialVerseTests
{
    private static Bible Make(string name, string bookName, params (int Chapter, int Verse, string Text)[] verses) =>
        new(name, name + ".xml",
        [
            new BibleBook(43, bookName, bookName[..2], [.. verses.GroupBy(v => v.Chapter).Select(g => new BibleChapter(g.Key, [.. g.Select(v => new BibleVerse(v.Verse, v.Text))]))]),
        ]);

    private static readonly Bible English = Make("English", "John",
        (3, 15, "that whoever believes in him may have eternal life."),
        (3, 16, "For God so loved the world, that he gave his only Son, that whoever believes in him should not perish."),
        (3, 17, "For God did not send his Son into the world to condemn the world, but in order that the world might be saved through him."));

    private static readonly Bible Dutch = Make("Nederlands", "Johannes",
        (3, 16, "Want zó lief heeft God de wereld gehad, dat Hij zijn eniggeboren Zoon gegeven heeft."),
        (3, 17, "Want God heeft zijn Zoon niet in de wereld gezonden om de wereld te veroordelen."));

    private static BiblePassageItem Passage(string text, Bible? second = null)
    {
        Assert.True(BibleReferenceParser.TryParse(text, out var reference), text);
        return BiblePassageItem.Create(English, reference, second)!;
    }

    [Fact]
    public void A_and_b_take_the_first_or_second_half_of_a_verse()
    {
        var first = Passage("John 3:16a");
        Assert.Equal("John 3:16a", first.Reference);
        Assert.Equal("For God so loved the world, that he gave his only Son,", first.Verses.Single().Text);
        Assert.Equal("that whoever believes in him should not perish.", Passage("Jn 3:16b").Verses.Single().Text);

        var range = Passage("John 3:16b-17a", Dutch);
        Assert.Equal("John 3:16b-17a", range.Reference);
        Assert.Equal(["that whoever believes in him should not perish.", "For God did not send his Son into the world to condemn the world,"], range.Verses.Select(v => v.Text));
        Assert.Equal("dat Hij zijn eniggeboren Zoon gegeven heeft.", range.SecondVerses[0].Text);

        // A part at the start of a range that begins there, or at the end of one that ends there, is the whole verse.
        Assert.Equal(3, Passage("John 3:15a-17b").Verses.Count);
        Assert.Equal(English.GetBook(43)!.GetChapter(3)!.GetVerse(15)!.Text, Passage("John 3:15a-17b").Verses[0].Text);
        Assert.Equal("John 3:16", Passage("John 3:16a-16b").Reference);
        Assert.False(BibleReferenceParser.TryParse("John 3:16c", out _));
    }

    [Fact]
    public void Verses_are_cut_at_the_punctuation_nearest_the_middle_or_else_at_a_space()
    {
        Assert.Equal(("One two three,", "four five six"), VerseParts.Split("One two three, four five six"));
        Assert.Equal(("One two three", "four five six"), VerseParts.Split("One two three four five six"));
        Assert.Equal(("神爱", "世人"), VerseParts.Split("神爱世人"));
        Assert.Equal(("Amen", string.Empty), VerseParts.Split("Amen"));
        Assert.Equal("John 3:16b-4:2a", new BibleReference("John", 3, 16, 4, 2) { FromPart = 'b', ToPart = 'a' }.ToString());
        Assert.Equal("x", new BibleReference("John", 3, null, 4, null).TextOf(3, 1, "x"));
    }

    [Fact]
    public void Bible_slides_carry_their_own_font_size_range()
    {
        var slides = Passage("John 3:16-17").BuildSlides(new SlideOptions { BibleMinFontSize = 30, BibleMaxFontSize = 60 });
        Assert.All(slides, s => Assert.Equal((30d, 60d), (s.MinFontSize!.Value, s.MaxFontSize!.Value)));
        Assert.Null(Passage("John 3:16").BuildSlides(new SlideOptions())[0].MinFontSize);
        var settings = new Core.Settings.AppSettings { BibleMinFontSize = 20, BibleMaxFontSize = 50 };
        Assert.Equal((20d, 50d), (settings.ToSlideOptions().BibleMinFontSize!.Value, settings.ToSlideOptions().BibleMaxFontSize!.Value));
    }
}
