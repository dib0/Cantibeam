using Cantibeam.Core.Bible;
using Cantibeam.Core.Schedules;

namespace Cantibeam.Tests;

/// <summary>Searching the Bible text, and a second translation beside the first.</summary>
public class BibleSearchTests
{
    private static Bible Make(string name, string bookName, params (int Chapter, int Verse, string Text)[] verses) =>
        new(name, name + ".xml",
        [
            new BibleBook(43, bookName, bookName[..2], [.. verses.GroupBy(v => v.Chapter).Select(g => new BibleChapter(g.Key, [.. g.Select(v => new BibleVerse(v.Verse, v.Text))]))]),
        ]);

    private static readonly Bible English = Make("English", "John",
        (1, 1, "In the beginning was the Word."),
        (3, 16, "For God so loved the world, that he gave his only Son."),
        (3, 17, "For God did not send his Son to condemn the world."),
        (3, 18, "Whoever believes in him is not condemned."));

    private static readonly Bible Dutch = Make("Nederlands", "Johannes",
        (3, 16, "Want zó lief heeft God de wereld gehad."),
        (3, 17, "Want God heeft zijn Zoon niet gezonden om de wereld te veroordelen."));

    [Fact]
    public void Every_word_must_be_at_the_start_of_a_word_in_the_verse_ignoring_case_and_accents()
    {
        Assert.Equal(["John 3:16", "John 3:17"], BibleSearch.Find(English, "WORLD god", cancellationToken: TestContext.Current.CancellationToken).Select(h => h.Reference));
        Assert.Equal(["John 3:16"], BibleSearch.Find(English, "lov world", cancellationToken: TestContext.Current.CancellationToken).Select(h => h.Reference)); // "lov" finds "loved"
        Assert.Empty(BibleSearch.Find(English, "oved", cancellationToken: TestContext.Current.CancellationToken)); // not in the middle of a word
        Assert.Equal(["Johannes 3:16"], BibleSearch.Find(Dutch, "zo lief", cancellationToken: TestContext.Current.CancellationToken).Select(h => h.Reference)); // "zó"
        Assert.Equal("John 3:18  Whoever believes in him is not condemned.", BibleSearch.Find(English, "believes", cancellationToken: TestContext.Current.CancellationToken).Single().ToString());

        Assert.Empty(BibleSearch.Find(English, "  ", cancellationToken: TestContext.Current.CancellationToken));
        Assert.Empty(BibleSearch.Find(English, "a", cancellationToken: TestContext.Current.CancellationToken)); // too short to search
        Assert.Single(BibleSearch.Find(English, "the", limit: 1, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Throws<OperationCanceledException>(() => BibleSearch.Find(English, "world", cancellationToken: new CancellationToken(true)));
    }

    [Fact]
    public void Words_of_scripts_without_spaces_match_anywhere()
    {
        var chinese = Make("和合本", "约翰福音", (3, 16, "神爱世人，甚至将他的独生子赐给他们。"));
        Assert.Single(BibleSearch.Find(chinese, "世人", cancellationToken: TestContext.Current.CancellationToken));
        Assert.Empty(BibleSearch.Find(chinese, "天国", cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void A_second_translation_takes_the_same_verses_and_goes_beside_the_first()
    {
        Assert.True(BibleReferenceParser.TryParse("John 3:16-18", out var reference));
        var passage = BiblePassageItem.Create(English, reference, Dutch)!;
        Assert.True(passage.HasSecond);
        Assert.Equal("John 3:16-18 (English / Nederlands)", passage.Title);
        Assert.Equal([16, 17], passage.SecondVerses.Select(v => v.Verse)); // 3:18 is not in it

        var slides = passage.BuildSlides(new SlideOptions { MaxVersesPerSlide = 2, MaxCharsPerBibleSlide = 1000 });
        Assert.Equal(2, slides.Count);
        Assert.True(slides[0].SideBySide);
        Assert.Equal("16 Want zó lief heeft God de wereld gehad. 17 Want God heeft zijn Zoon niet gezonden om de wereld te veroordelen.", Assert.Single(slides[0].TranslationLines));
        Assert.Equal(["John 3:16-18 (English / Nederlands)"], slides[0].FooterLines);
        Assert.False(slides[1].SideBySide); // 3:18 only in the first
        Assert.Empty(slides[1].TranslationLines);

        // Both texts count towards a full slide.
        Assert.Equal(3, passage.BuildSlides(new SlideOptions { MaxVersesPerSlide = 5, MaxCharsPerBibleSlide = 110 }).Count);

        // The same Bible twice, or a Bible without the book, adds nothing.
        Assert.False(BiblePassageItem.Create(English, reference, English)!.HasSecond);
        var other = new Bible("Other", "o.xml", [new BibleBook(1, "Genesis", "Ge", [])]);
        var single = BiblePassageItem.Create(English, reference, other)!;
        Assert.False(single.HasSecond);
        Assert.Equal("John 3:16-18 (English)", single.Title);
    }

    [Fact]
    public async Task The_second_translation_is_kept_in_the_schedule_file()
    {
        var dir = Directory.CreateTempSubdirectory("cantibeam-bible2-").FullName;
        try
        {
            Assert.True(BibleReferenceParser.TryParse("John 3:16", out var reference));
            var schedule = new Schedule();
            schedule.Items.Add(BiblePassageItem.Create(English, reference, Dutch)!);
            schedule.Items.Add(BiblePassageItem.Create(English, reference)!);
            var path = Path.Combine(dir, "s" + ScheduleFile.Extension);
            await ScheduleFile.SaveAsync(schedule, path, embedMedia: false, TestContext.Current.CancellationToken);
            var loaded = await ScheduleFile.LoadAsync(path, Path.Combine(dir, "media"), TestContext.Current.CancellationToken);
            var two = (BiblePassageItem)loaded.Items[0];
            Assert.Equal("Nederlands", two.SecondBibleName);
            Assert.Equal("Want zó lief heeft God de wereld gehad.", Assert.Single(two.SecondVerses).Text);
            Assert.False(((BiblePassageItem)loaded.Items[1]).HasSecond);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
