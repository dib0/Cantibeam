using System.Text;
using Cantibeam.Core.Bible;

namespace Cantibeam.Tests;

/// <summary>Bible files on disk: other XML layouts, damaged or oversized files, and looking passages up.</summary>
public sealed class BibleFileTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-bible-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<Bible> Load(string xml, string path = "fallback name.xml") =>
        BibleLoader.LoadAsync(new MemoryStream(Encoding.UTF8.GetBytes(xml)), path, Ct);

    [Fact]
    public async Task Osis_books_chapters_and_verses_are_numbered_from_their_ids()
    {
        var bible = await Load("""
            <osis><osisText>
              <header><work><title>Not the name</title></work></header>
              <div type="book" osisID="Gen">
                <chapter osisID="Gen.1">
                  <verse osisID="Gen.1.1">In the beginning</verse>
                  <verse osisID="Gen.1.2"/>
                  <verse osisID="3">And God said</verse>
                  <verse>Unnumbered</verse>
                </chapter>
              </div>
            </osisText></osis>
            """);

        Assert.Equal("fallback name", bible.Name);
        var genesis = Assert.Single(bible.Books);
        Assert.Equal((1, "Genesis", "Genesis"), (genesis.Number, genesis.Name, genesis.ShortName));
        Assert.Equal("Genesis", genesis.ToString());
        var chapter = genesis.GetChapter(1)!;
        Assert.Equal([1, 3, 3], chapter.Verses.Select(v => v.Number));
        Assert.Equal("Unnumbered", chapter.Verses[2].Text);
    }

    [Fact]
    public async Task Zefania_names_can_come_from_the_information_title_and_short_forms_work()
    {
        var bible = await Load("""
            <XMLBIBLE>
              <INFORMATION><title> From Info </title><title>Second</title></INFORMATION>
              <b n="Ruth"><c><v n="2">Two</v><v n="1">One</v></c><c n="3"><v>Three</v></c></b>
              <c><v>Book chosen automatically</v></c>
            </XMLBIBLE>
            """);

        Assert.Equal("From Info", bible.Name);
        Assert.Equal("From Info", bible.ToString());
        Assert.Equal(["Ruth", "Exodus"], bible.Books.Select(b => b.Name));
        var ruth = bible.Books[0];
        Assert.Equal("One", ruth.GetChapter(1)!.GetVerse(1)!.Text); // verses out of order are still found
        Assert.Null(ruth.GetChapter(1)!.GetVerse(5));
        Assert.Equal("Three", ruth.GetChapter(3)!.GetVerse(1)!.Text); // chapter 2 is missing
        Assert.Null(ruth.GetChapter(2));
        Assert.Null(bible.GetBook(3));
    }

    [Fact]
    public async Task Missing_and_oversized_files_are_refused()
    {
        var missing = Path.Combine(_dir, "missing.xml");
        var error = await Assert.ThrowsAsync<FileNotFoundException>(() => BibleLoader.LoadAsync(missing, Ct));
        Assert.Equal(missing, error.FileName);

        var huge = Path.Combine(_dir, "huge.xml");
        await using (var file = File.Create(huge))
        {
            file.SetLength(BibleLoader.MaxFileBytes + 1);
        }

        var tooLarge = await Assert.ThrowsAsync<InvalidDataException>(() => BibleLoader.LoadAsync(huge, Ct));
        Assert.Equal("Bible file is larger than 64 MB.", tooLarge.Message);
    }

    [Fact]
    public async Task A_library_reports_files_it_cannot_use_and_finds_bibles_by_file_name()
    {
        var library = new BibleLibrary();
        var changes = 0;
        library.Changed += (_, _) => changes++;
        Assert.Empty(await library.LoadDirectoryAsync(Path.Combine(_dir, "nope"), Ct));
        Assert.Equal(0, changes);

        await File.WriteAllTextAsync(Path.Combine(_dir, "kjv.xml"), """<XMLBIBLE biblename="King James"><BIBLEBOOK bnumber="1"><CHAPTER cnumber="1"><VERS vnumber="1">In the beginning</VERS></CHAPTER></BIBLEBOOK></XMLBIBLE>""", Ct);
        await File.WriteAllTextAsync(Path.Combine(_dir, "empty.xml"), "<XMLBIBLE/>", Ct);
        await File.WriteAllTextAsync(Path.Combine(_dir, "broken.xml"), "<XMLBIBLE><unclosed>", Ct);
        await File.WriteAllTextAsync(Path.Combine(_dir, "notes.txt"), "not a Bible", Ct);

        var errors = await library.LoadDirectoryAsync(_dir, Ct);

        Assert.Equal(1, changes);
        Assert.Equal(2, errors.Count);
        Assert.Contains("empty.xml: no books found", errors);
        Assert.Contains(errors, e => e.StartsWith("broken.xml: ", StringComparison.Ordinal));
        Assert.Equal("King James", Assert.Single(library.Bibles).Name);
        Assert.Same(library.Bibles[0], library.Find("KJV"));
        Assert.Same(library.Bibles[0], library.Find("king james"));
        Assert.Null(library.Find("Vulgate"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    [InlineData("John")]
    [InlineData("3:16")]
    public void Text_that_is_not_a_reference_is_refused(string? text) =>
        Assert.False(BibleReferenceParser.TryParse(text, out _));

    [Fact]
    public void Very_long_text_is_not_parsed_as_a_reference() =>
        Assert.False(BibleReferenceParser.TryParse("John " + new string(' ', 100) + "3:16", out _));

    [Fact]
    public async Task Looking_up_unknown_books_or_chapters_finds_nothing()
    {
        var bible = await Load("""<XMLBIBLE><BIBLEBOOK bnumber="19" bname="Psalmen"><CHAPTER cnumber="23"><VERS vnumber="1">De Heer is mijn herder</VERS></CHAPTER></BIBLEBOOK></XMLBIBLE>""");

        Assert.Equal(19, BibleReferenceParser.FindBook(bible, "ps")!.Number); // English alias
        Assert.Equal(19, BibleReferenceParser.FindBook(bible, "Psalms")!.Number); // English name prefix
        Assert.Null(BibleReferenceParser.FindBook(bible, "  "));
        Assert.Null(BibleReferenceParser.FindBook(bible, "Jn")); // alias of a book this Bible lacks
        Assert.Null(BibleReferenceParser.FindBook(bible, "Revelation"));

        Assert.True(BibleReferenceParser.TryParse("Revelation 1:1", out var unknownBook));
        Assert.Empty(BibleReferenceParser.Resolve(bible, unknownBook, out var none));
        Assert.Null(none);

        Assert.True(BibleReferenceParser.TryParse("Psalm 22-23", out var chapters));
        var verses = BibleReferenceParser.Resolve(bible, chapters, out var psalms);
        Assert.Equal("Psalmen", psalms!.Name);
        Assert.Equal("De Heer is mijn herder", Assert.Single(verses).Verse.Text);
        Assert.Equal("Book 99", BookNames.English(99));
    }
}
