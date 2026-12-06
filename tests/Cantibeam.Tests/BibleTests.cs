using System.Text;
using Cantibeam.Core.Bible;
using Cantibeam.Core.Schedules;

namespace Cantibeam.Tests;

public class BibleTests
{
    private const string Zefania = """
        <?xml version="1.0" encoding="utf-8"?>
        <XMLBIBLE biblename="Test Version">
          <INFORMATION><title>Ignored title</title></INFORMATION>
          <BIBLEBOOK bnumber="43" bname="John" bsname="Jn">
            <CHAPTER cnumber="3">
              <CAPTION>Heading</CAPTION>
              <VERS vnumber="16">For God so <STYLE>loved</STYLE> the world<NOTE>a note</NOTE>,</VERS>
              <VERS vnumber="17">For God sent not his Son</VERS>
              <VERS vnumber="18">He that believeth</VERS>
            </CHAPTER>
            <CHAPTER cnumber="4"><VERS vnumber="1">When therefore</VERS></CHAPTER>
          </BIBLEBOOK>
          <BIBLEBOOK bnumber="46" bname="1 Corinthians"><CHAPTER cnumber="13"><VERS vnumber="4">Charity suffereth long</VERS></CHAPTER></BIBLEBOOK>
        </XMLBIBLE>
        """;

    private static Task<Bible> Load(string xml) =>
        BibleLoader.LoadAsync(new MemoryStream(Encoding.UTF8.GetBytes(xml)), "test.xml", TestContext.Current.CancellationToken);

    [Fact]
    public async Task Loads_zefania_and_strips_notes()
    {
        var bible = await Load(Zefania);
        Assert.Equal("Test Version", bible.Name);
        Assert.Equal(2, bible.Books.Count);
        Assert.Equal("For God so loved the world,", bible.Books[0].GetChapter(3)!.GetVerse(16)!.Text);
    }

    [Fact]
    public async Task Refuses_external_entities()
    {
        const string evil = """<?xml version="1.0"?><!DOCTYPE x [<!ENTITY e SYSTEM "file:///etc/passwd">]><XMLBIBLE><BIBLEBOOK bnumber="1"><CHAPTER cnumber="1"><VERS vnumber="1">&e;</VERS></CHAPTER></BIBLEBOOK></XMLBIBLE>""";
        await Assert.ThrowsAsync<System.Xml.XmlException>(() => Load(evil));
    }

    [Theory]
    [InlineData("John 3:16", "John", 3, 16, null, null)]
    [InlineData("1 Cor 13:4-7", "1 Cor", 13, 4, null, 7)]
    [InlineData("jn 3:16-4:1", "jn", 3, 16, 4, 1)]
    [InlineData("Psalm 23", "Psalm", 23, null, null, null)]
    [InlineData("John 3-4", "John", 3, null, 4, null)]
    public void Parses_references(string text, string book, int chapter, int? from, int? toChapter, int? to)
    {
        Assert.True(BibleReferenceParser.TryParse(text, out var r));
        Assert.Equal(new BibleReference(book, chapter, from, toChapter, to), r);
    }

    [Fact]
    public async Task Resolves_passage_across_chapters_and_builds_slides()
    {
        var bible = await Load(Zefania);
        Assert.True(BibleReferenceParser.TryParse("jn 3:17-4:1", out var reference));
        var item = BiblePassageItem.Create(bible, reference)!;
        Assert.Equal(3, item.Verses.Count);
        Assert.Equal("John 3:17-4:1", item.Reference);
        var slides = item.BuildSlides(new SlideOptions { MaxVersesPerSlide = 2 });
        Assert.Equal(2, slides.Count);
        Assert.StartsWith("3:17 For God sent", slides[0].Lines[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Finds_books_by_alias_and_prefix()
    {
        var bible = await Load(Zefania);
        Assert.Equal(46, BibleReferenceParser.FindBook(bible, "1cor")!.Number);
        Assert.Equal(43, BibleReferenceParser.FindBook(bible, "Jn")!.Number);
    }
}
