using Cantibeam.Core.Lyrics;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;

namespace Cantibeam.Tests;

/// <summary>Singing only some verses of a song in one service: "Psalm 42: 1, 3 en 5".</summary>
public sealed class VerseSelectionTests
{
    private const string WithChorus = "Verse 1\nOne\n\nChorus\nRefrain\n\nVerse 2\nTwo\n\nVerse 3\nThree";

    [Theory]
    [InlineData("1, 3 en 5", new[] { 1, 3, 5 })]
    [InlineData("1-3", new[] { 1, 2, 3 })]
    [InlineData("2 and 4; 1", new[] { 2, 4, 1 })]
    [InlineData("1 – 2, 2, 7", new[] { 1, 2, 7 })]
    [InlineData("1 und 3", new[] { 1, 3 })]
    [InlineData("4 y 5", new[] { 4, 5 })]
    [InlineData("1 & 2", new[] { 1, 2 })]
    public void Verse_lists_are_read_as_a_liturgy_writes_them(string text, int[] verses) =>
        Assert.Equal(verses, VerseSelection.Parse(text));

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("all")]
    [InlineData("0")]
    [InlineData("3-1")]
    [InlineData("1-999")]
    [InlineData("1, x")]
    [InlineData("1-")]
    public void Other_text_is_not_a_verse_list(string? text) => Assert.Null(VerseSelection.Parse(text));

    [Fact]
    public void Skipped_verses_take_the_chorus_after_them_along()
    {
        var song = new Song { Title = "Song", Lyrics = WithChorus, Sequence = "V1 C V2 C V3 C" };
        string Shown(string? verses) => string.Join(" ", new SongItem(song) { Verses = verses }.SectionsShown().Select(s => s.Lines[0]));

        Assert.Equal("One Refrain Two Refrain Three Refrain", Shown(null));
        Assert.Equal("One Refrain Three Refrain", Shown("1, 3"));
        Assert.Equal("Two Refrain", Shown("2"));
        Assert.Equal("One Refrain Two Refrain Three Refrain", Shown("9"));
        Assert.Equal([1, 2, 3], VerseSelection.Available(song.GetSectionsInSequence()));
    }

    [Fact]
    public void Plain_stanzas_count_as_verses_and_a_verse_keeps_its_untitled_blocks()
    {
        var psalm = new Song { Title = "Psalm 42", Lyrics = "First\n\nSecond\n\nThird" };
        Assert.Equal(["First", "Third"], new SongItem(psalm) { Verses = "1, 3" }.SectionsShown().Select(s => s.Lines[0]));
        Assert.Equal([1, 2, 3], VerseSelection.Available(psalm.GetSections()));

        var split = new Song { Title = "Long", Lyrics = "Vers 1\nalpha\n\nbeta\n\nCouplet 2\ngamma\n\nStrophe 3\ndelta" };
        Assert.Equal(["alpha", "beta", "delta"], new SongItem(split) { Verses = "1,3" }.SectionsShown().Select(s => s.Lines[0]));
        SongSection[] keys = [new("V1", ["alpha"], []), new("Vers2", ["beta"], []), new("Bridge", ["gamma"], [])];
        Assert.Equal(["beta", "gamma"], VerseSelection.Apply(keys, [2]).Select(s => s.Lines[0]));
        Assert.Equal([1, 2], VerseSelection.Available(keys));
    }

    [Fact]
    public void The_item_title_names_the_verses_and_the_slides_and_translation_follow()
    {
        var song = new Song
        {
            Title = "Psalm 42", Lyrics = "First\n\nSecond\n\nThird",
            Translations = new Dictionary<string, string>(StringComparer.Ordinal) { ["English"] = "Eins\n\nZwei\n\nDrei" },
        };
        var item = new SongItem(song) { Translation = "English" };
        var changed = new List<string?>();
        item.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        item.Verses = " 3 en 1 ";
        Assert.Equal("3, 1", item.Verses);
        Assert.Equal("Psalm 42: 3, 1", item.Title);
        Assert.Equal(["Verses", "Title"], changed);
        var slides = item.BuildSlides(new SlideOptions());
        Assert.Equal(["First", "Third"], slides.Select(s => s.Lines[0]));
        Assert.Equal(["Eins", "Drei"], slides.Select(s => s.TranslationLines[0]));

        item.Verses = "not verses";
        Assert.Null(item.Verses);
        Assert.Equal("Psalm 42", item.Title);
    }

    [Fact]
    public void The_choice_is_kept_in_the_schedule_file()
    {
        var song = new Song { Title = "Psalm 42", Lyrics = "First\n\nSecond" };
        var json = ScheduleFile.ItemsToJson([new SongItem(song) { Verses = "2" }, new SongItem(song)], p => p);
        var back = ScheduleFile.ItemsFromJson(json, p => p);
        Assert.Equal("2", ((SongItem)back[0]).Verses);
        Assert.Null(((SongItem)back[1]).Verses);
    }
}
