using System.IO.Compression;
using System.Xml.Linq;
using Cantibeam.App.Services;
using Cantibeam.Core.Schedules;

namespace Cantibeam.App.Tests.Services;

/// <summary>Slides that change on a click become a slide for each step, in the form PowerPoint stores them.</summary>
public sealed class PresentationBuildsTests : IDisposable
{
    private const string Namespaces = "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\"";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";

    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-builds-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string Shape(int id, params string[] paragraphs) =>
        $"<p:sp><p:nvSpPr><p:cNvPr id=\"{id}\" name=\"s{id}\"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr><p:spPr/><p:txBody><a:bodyPr/>{string.Concat(paragraphs.Select(t => $"<a:p><a:r><a:rPr lang=\"en-US\"><a:solidFill><a:srgbClr val=\"FF0000\"/></a:solidFill></a:rPr><a:t>{t}</a:t></a:r></a:p>"))}</p:txBody></p:sp>";

    private static string Effect(int shape, bool show, string node, int? paragraph = null) =>
        $"<p:par><p:cTn nodeType=\"{node}\"><p:childTnLst><p:set><p:cBhvr><p:cTn/><p:tgtEl><p:spTgt spid=\"{shape}\">{(paragraph is { } n ? $"<p:txEl><p:pRg st=\"{n}\" end=\"{n}\"/></p:txEl>" : string.Empty)}</p:spTgt></p:tgtEl><p:attrNameLst><p:attrName>style.visibility</p:attrName></p:attrNameLst></p:cBhvr><p:to><p:strVal val=\"{(show ? "visible" : "hidden")}\"/></p:to></p:set></p:childTnLst></p:cTn></p:par>";

    // Each group is what one click starts.
    private static string Slide(string shapes, params string[] groups) =>
        $"<p:sld {Namespaces}><p:cSld><p:spTree>{shapes}</p:spTree></p:cSld>" + (groups.Length == 0 ? string.Empty :
            $"<p:timing><p:tnLst><p:par><p:cTn nodeType=\"tmRoot\"><p:childTnLst><p:seq><p:cTn nodeType=\"mainSeq\"><p:childTnLst>{string.Concat(groups.Select(g => $"<p:par><p:cTn><p:childTnLst>{g}</p:childTnLst></p:cTn></p:par>"))}</p:childTnLst></p:cTn></p:seq></p:childTnLst></p:cTn></p:par></p:tnLst></p:timing>") + "</p:sld>";

    private string Deck(params string[] slides) => Deck(slides, null);

    private string Deck(string[] slides, string?[]? notes)
    {
        var path = Path.Combine(_dir, "deck.pptx");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        void Add(string name, string xml)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(xml);
        }

        const string Type = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";
        Add("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>");
        Add("ppt/presentation.xml", $"<p:presentation {Namespaces} firstSlideNum=\"5\"><p:sldIdLst>{string.Concat(slides.Select((_, i) => $"<p:sldId id=\"{256 + i}\" r:id=\"r{i}\"/>"))}</p:sldIdLst><p:extLst><p:ext uri=\"x\"><p14:sectionLst xmlns:p14=\"urn:p14\"/></p:ext></p:extLst></p:presentation>");
        Add("ppt/_rels/presentation.xml.rels", $"<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">{string.Concat(slides.Select((_, i) => $"<Relationship Id=\"r{i}\" Type=\"{Type}slide\" Target=\"slides/slide{i}.xml\"/>"))}</Relationships>");
        for (var i = 0; i < slides.Length; i++)
        {
            Add($"ppt/slides/slide{i}.xml", slides[i]);
            if (notes?[i] is { } note)
            {
                Add($"ppt/notesSlides/n{i}.xml", $"<p:notes {Namespaces}><p:cSld><p:spTree><p:sp><p:nvSpPr><p:nvPr><p:ph type=\"sldNum\"/></p:nvPr></p:nvSpPr><p:txBody><a:p><a:fld><a:t>7</a:t></a:fld></a:p></p:txBody></p:sp><p:sp><p:nvSpPr><p:nvPr><p:ph type=\"body\" idx=\"1\"/></p:nvPr></p:nvSpPr><p:txBody>{note}</p:txBody></p:sp></p:spTree></p:cSld></p:notes>");
            }

            Add($"ppt/slides/_rels/slide{i}.xml.rels", $"<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"a\" Type=\"{Type}slideLayout\" Target=\"../x.xml\"/><Relationship Id=\"b\" Type=\"{Type}notesSlide\" Target=\"../notesSlides/n{i}.xml\"/></Relationships>");
        }

        return path;
    }

    /// <summary>Splits the deck and reads back, in order, the text that can be seen on each slide.</summary>
    private (IReadOnlyList<PresentationBuilds.Page>? Pages, List<string> Texts, ZipArchive? Zip) Split(string deck)
    {
        var target = Path.Combine(_dir, "steps.pptx");
        if (PresentationBuilds.Split(deck, target) is not { } pages)
        {
            Assert.False(File.Exists(target));
            return (null, [], null);
        }

        var zip = ZipFile.OpenRead(target);
        XDocument Load(string name)
        {
            using var stream = zip.GetEntry(name)!.Open();
            return XDocument.Load(stream);
        }

        var links = Load("ppt/_rels/presentation.xml.rels").Root!.Elements().ToDictionary(e => (string)e.Attribute("Id")!, e => (string)e.Attribute("Target")!);
        var texts = Load("ppt/presentation.xml").Descendants().Where(e => e.Name.LocalName == "sldId")
            .Select(id => Load("ppt/" + links[(string)id.Attributes().Single(a => a.Name.LocalName == "id" && a.Name.NamespaceName.Length > 0)!]))
            .Select(slide => string.Join("|", slide.Descendants(A + "r").Where(r => r.Element(A + "rPr")?.Element(A + "noFill") is null).Select(r => r.Element(A + "t")!.Value))).ToList();
        return (pages, texts, zip);
    }

    [Fact]
    public void Bullet_points_that_appear_on_a_click_get_a_slide_each()
    {
        const string Number = "<p:sp><p:nvSpPr><p:cNvPr id=\"9\" name=\"n\"/></p:nvSpPr><p:txBody><a:p><a:fld type=\"slidenum\"><a:rPr/><a:t>1</a:t></a:fld></a:p></p:txBody></p:sp>";
        var (pages, texts, zip) = Split(Deck(
            Slide(Shape(2, "Title") + Shape(3, "One", "Two"), Effect(3, true, "clickEffect", 0), Effect(3, true, "clickEffect", 1)),
            Slide(Shape(2, "Still") + Number)));
        using (zip)
        {
            Assert.Equal(["Title", "Title|One", "Title|One|Two", "Still|6"], texts); // The slide keeps its own number.
            Assert.Equal(["001-1", "001-2", "001-3", "002"], pages!.Select(p => p.Name));

            // The text that is not there yet still takes its place, and nothing is left to animate.
            using (var reader = new StreamReader(zip!.GetEntry("ppt/slides/slide0.xml")!.Open()))
            {
                var first = reader.ReadToEnd();
                Assert.Contains("Two", first, StringComparison.Ordinal);
                Assert.DoesNotContain("timing", first, StringComparison.Ordinal);
            }

            using var links = new StreamReader(zip.GetEntry("ppt/slides/_rels/cantibeam1_2.xml.rels")!.Open());
            var own = links.ReadToEnd();
            Assert.Contains("slideLayout", own, StringComparison.Ordinal);
            Assert.DoesNotContain("notesSlide", own, StringComparison.Ordinal);
        }

        // The labels follow the slide numbers of the presentation.
        var item = new PresentationItem("deck.pptx") { Pages = [.. pages!.Select(p => Path.Combine("cache", p.Name + ".png"))] };
        Assert.Equal(["Slide 1.1", "Slide 1.2", "Slide 1.3", "Slide 2"], item.BuildSlides(new SlideOptions()).Select(s => s.Label));
        Assert.Equal("Slide 1", Assert.Single(new PresentationItem("x.pdf") { Pages = ["a-b.png"] }.BuildSlides(new SlideOptions())).Label);
    }

    [Fact]
    public async Task Speaker_notes_belong_to_the_slide_number_whatever_its_steps()
    {
        var deck = Deck(
            [Slide(Shape(2, "One", "Two"), Effect(2, true, "clickEffect", 1)), Slide(Shape(2, "Still")), Slide(Shape(2, "Last"))],
            ["<a:p><a:r><a:t>Welcome </a:t></a:r><a:r><a:t>everyone</a:t></a:r></a:p><a:p><a:r><a:t>Wait</a:t></a:r><a:br/><a:r><a:t>a moment</a:t></a:r></a:p>", "<a:p/>", "<a:p><a:r><a:t>Amen</a:t></a:r></a:p>"]);
        Assert.Equal(new Dictionary<int, string> { [1] = "Welcome everyone\nWait\na moment", [3] = "Amen" }, PresentationNotes.Read(deck));
        using var renderer = new PresentationRenderer(Path.Combine(_dir, "cache"));
        var notes = await renderer.NotesAsync(deck, TestContext.Current.CancellationToken);
        Assert.Equal(2, notes.Count);

        var item = new PresentationItem(deck) { Pages = ["001-1.png", "001-2.png", "002.png", "003.png"], Notes = notes };
        Assert.Equal([true, true, false, true], item.BuildSlides(new SlideOptions()).Select(s => s.HasNotes));

        // A file that is no presentation, or one without notes, is no problem.
        var broken = Path.Combine(_dir, "broken.pptx");
        await File.WriteAllTextAsync(broken, "protected", TestContext.Current.CancellationToken);
        Assert.Empty(PresentationNotes.Read(broken));
        Assert.Empty(PresentationNotes.Read(Path.Combine(_dir, "gone.pptx")));
        Assert.Empty(await renderer.NotesAsync(Path.Combine(_dir, "gone.odp"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Hidden_slides_keep_their_number()
    {
        var pages = PresentationBuilds.Slides(Deck(Slide(Shape(2, "A")), Slide(Shape(2, "B")).Replace("<p:sld ", "<p:sld show=\"0\" ", StringComparison.Ordinal), Slide(Shape(2, "C"))));
        Assert.Equal([("001", false), ("002", true), ("003", false)], pages!.Select(p => (p.Name, p.IsHidden)));
        Assert.Null(PresentationBuilds.Slides(Path.Combine(_dir, "gone.pptx")));
    }

    [Fact]
    public void Shapes_come_and_go_together_with_their_click()
    {
        var (pages, texts, zip) = Split(Deck(Slide(Shape(2, "Auto") + Shape(3, "B") + Shape(4, "C") + Shape(5, "Leaves"),
            Effect(2, true, "afterEffect"), // by itself as the slide opens
            Effect(3, true, "clickEffect") + Effect(4, true, "withEffect"),
            "<p:par><p:cTn nodeType=\"clickEffect\"/></p:par>", // only a movement: no picture of its own
            Effect(3, false, "clickEffect") + Effect(5, false, "afterEffect"),
            Effect(99, true, "clickEffect")))); // a shape that is no longer there
        using (zip)
        {
            Assert.Equal(["Auto|Leaves", "Auto|B|C|Leaves", "Auto|C"], texts);
            Assert.Equal(3, pages!.Count);
        }
    }

    [Fact]
    public void A_presentation_without_clicks_or_that_cannot_be_read_is_left_as_it_is()
    {
        Assert.Null(Split(Deck(Slide(Shape(2, "Still")), Slide(Shape(2, "Auto"), Effect(2, true, "afterEffect")))).Pages);

        var broken = Path.Combine(_dir, "broken.pptx");
        File.WriteAllText(broken, "protected");
        Assert.Null(Split(broken).Pages);
        using (var zip = ZipFile.Open(Path.Combine(_dir, "empty.pptx"), ZipArchiveMode.Create))
        {
            zip.CreateEntry("x");
        }

        Assert.Null(Split(Path.Combine(_dir, "empty.pptx")).Pages);
    }
}
