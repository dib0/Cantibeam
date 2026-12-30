using System.IO.Compression;
using System.Text;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Schedules.Booklets;
using Cantibeam.Core.Songs;

namespace Cantibeam.Tests;

/// <summary>A schedule as a file for musicians: the order of service, then every song on a page of its own.</summary>
public sealed class BookletTests
{
    private static List<ScheduleItem> Items() =>
    [
        new OverviewItem("Order"),
        new TextItem("Welcome", "Good morning"),
        new SongItem(new Song { Title = "Amazing Grace", Author = "John Newton", Ccli = "22025", Key = "G", Lyrics = "Verse 1\nG       C\nAmazing grace, how sweet the sound\nthat saved a wretch like me\n\nVerse 2\nTwas grace that taught my heart to fear" }),
        new SongItem(new Song { Title = "Stille Nacht – Ære være", Lyrics = "Stille Nacht, heilige Nacht\nAlles schläft, einsam wacht" }),
    ];

    [Fact]
    public void A_booklet_has_the_order_first_and_then_a_page_for_each_song()
    {
        var booklet = Booklet.Of("Morning  service", new DateOnly(2027, 3, 7), "St. Example", Items(), withChords: false);

        Assert.Equal("Morning service", booklet.Title);
        Assert.Equal(3, booklet.Pages.Count);
        var front = booklet.Pages[0].Groups.SelectMany(g => g).ToList();
        Assert.Equal(("Morning service", BookletStyle.Title), (front[0].Text, front[0].Style));
        Assert.StartsWith("St. Example · ", front[1].Text, StringComparison.Ordinal);
        Assert.Equal(["Order of service", "1. Welcome (Announcement)", "2. Amazing Grace (Song)", "3. Stille Nacht – Ære være (Song)"], front.Skip(2).Select(l => l.Text));

        // Without chords: the words only, and no key.
        var grace = booklet.Pages[1].Groups;
        Assert.Equal(["Amazing Grace", "John Newton · CCLI 22025"], grace[0].Select(l => l.Text));
        Assert.Equal(["Verse 1", "Amazing grace, how sweet the sound", "that saved a wretch like me"], grace[1].Select(l => l.Text));
        Assert.DoesNotContain(booklet.Pages.SelectMany(p => p.Groups).SelectMany(g => g), l => l.Style == BookletStyle.Chord);

        // With chords: the chord line above its lyrics, and the key.
        var band = Booklet.Of("Morning service", new DateOnly(2027, 3, 7), string.Empty, Items(), withChords: true).Pages[1].Groups;
        Assert.Equal("John Newton · CCLI 22025 · Key: G", band[0][1].Text);
        Assert.Equal([("Verse 1", BookletStyle.Heading), ("G       C", BookletStyle.Chord), ("Amazing grace, how sweet the sound", BookletStyle.Text)], band[1].Take(3).Select(l => (l.Text, l.Style)));

        Assert.Equal("2027-03-07 Advent 1 2", Booklet.FileName(" Advent: 1/2. ", new DateOnly(2027, 3, 7)));
        Assert.Equal("2027-03-07", Booklet.FileName(string.Empty, new DateOnly(2027, 3, 7)));
    }

    [Fact]
    public void The_pdf_has_a_page_for_the_order_and_for_each_song()
    {
        using var file = new MemoryStream();
        BookletPdf.Write(file, Booklet.Of("Morning service", new DateOnly(2027, 3, 7), "St. Example", Items(), withChords: true));
        var bytes = file.ToArray();
        var text = Encoding.Latin1.GetString(bytes);

        Assert.StartsWith("%PDF-1.4", text, StringComparison.Ordinal);
        Assert.EndsWith("%%EOF\n", text, StringComparison.Ordinal);
        Assert.Contains("/Count 3 ", text, StringComparison.Ordinal);
        Assert.Equal(3, Count(text, "/Type /Page "));

        // The table at the end says where every object starts.
        var start = int.Parse(text[(text.LastIndexOf("startxref\n", StringComparison.Ordinal) + 10)..].Split('\n')[0], System.Globalization.CultureInfo.InvariantCulture);
        Assert.StartsWith("xref\n0 14\n", text[start..], StringComparison.Ordinal);
        var rows = text[start..].Split('\n').Skip(3).Take(13).ToList();
        for (var i = 0; i < rows.Count; i++)
        {
            Assert.StartsWith($"{i + 1} 0 obj\n", text[int.Parse(rows[i][..10], System.Globalization.CultureInfo.InvariantCulture)..], StringComparison.Ordinal);
        }

        // What is on the pages: the letters of Western European languages are kept.
        var pages = Contents(bytes);
        Assert.Equal(3, pages.Count);
        Assert.Contains(Hex("Order of service"), pages[0], StringComparison.Ordinal);
        Assert.Contains(Hex("2. Amazing Grace (Song)"), pages[0], StringComparison.Ordinal);
        Assert.Contains(Hex("Morning service · 1/3"), pages[0], StringComparison.Ordinal);
        Assert.Contains("/F4 10.5 Tf", pages[1], StringComparison.Ordinal);
        Assert.Contains(Hex("G       C"), pages[1], StringComparison.Ordinal);
        Assert.DoesNotContain(Hex("Stille"), pages[1], StringComparison.Ordinal);
        Assert.Contains(Hex("Alles schläft, einsam wacht"), pages[2], StringComparison.Ordinal);
        Assert.Contains(Hex("Stille Nacht – Ære være"), pages[2], StringComparison.Ordinal);
    }

    [Fact]
    public void A_long_song_runs_on_to_a_next_page_and_long_lines_are_cut_in_step()
    {
        var verse = string.Join('\n', Enumerable.Range(1, 8).Select(i => $"Line {i} of this verse"));
        var lyrics = string.Join("\n\n", Enumerable.Range(1, 9).Select(i => $"Verse {i}\n{verse}"));
        var wide = "Verse 1\n" + new string(' ', 90) + "Am\n" + string.Join(' ', Enumerable.Repeat("word", 30));
        using var file = new MemoryStream();
        BookletPdf.Write(file, Booklet.Of("Long", new DateOnly(2027, 3, 7), "Ł ő 日本", [new SongItem(new Song { Title = "Long", Lyrics = lyrics }), new SongItem(new Song { Title = "Wide", Lyrics = wide })], withChords: true));
        var pages = Contents(file.ToArray());

        // The order, two pages for the long song (a verse is not cut in two), one for the wide one.
        Assert.Equal(4, pages.Count);
        Assert.Contains(Hex("Verse 1"), pages[1], StringComparison.Ordinal);
        Assert.DoesNotContain(Hex("Verse 9"), pages[1], StringComparison.Ordinal);
        Assert.Contains(Hex("Verse 9"), pages[2], StringComparison.Ordinal);
        var last = pages[1].Split('\n').Last(l => l.Contains(" Tf ", StringComparison.Ordinal) && !l.Contains("/F1 8 Tf", StringComparison.Ordinal));
        Assert.Contains(Hex("Line 8 of this verse"), last, StringComparison.Ordinal);

        // The chord far to the right moves to the second half together with the words under it.
        var rows = pages[3].Split('\n').Where(l => l.Contains("/F3 ", StringComparison.Ordinal) || l.Contains("/F4 ", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, rows.Count);
        Assert.Contains("/F3 ", rows[0], StringComparison.Ordinal);
        Assert.Contains("/F4 ", rows[1], StringComparison.Ordinal);
        Assert.Contains(Hex("Am"), rows[1], StringComparison.Ordinal);

        // Letters these fonts do not hold lose their accent (ő) or become a question mark (Ł, 日); the file stays whole.
        Assert.Contains(Hex("? o ?? · "), pages[0], StringComparison.Ordinal);
    }

    [Fact]
    public void The_word_file_starts_every_song_on_a_new_page()
    {
        using var file = new MemoryStream();
        BookletWord.Write(file, Booklet.Of("Morning <service> & more", new DateOnly(2027, 3, 7), "St. Example", Items(), withChords: true));
        file.Position = 0;
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        Assert.Equal(["[Content_Types].xml", "_rels/.rels", "docProps/core.xml", "word/document.xml"], zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
        using var reader = new StreamReader(zip.GetEntry("word/document.xml")!.Open(), Encoding.UTF8);
        var xml = reader.ReadToEnd();
        var document = System.Xml.Linq.XDocument.Parse(xml);
        System.Xml.Linq.XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        var paragraphs = document.Descendants(w + "p").ToList();

        // Two songs, so two page breaks, each on a song's title.
        var breaks = paragraphs.Where(p => p.Descendants(w + "pageBreakBefore").Any()).Select(p => p.Value).ToList();
        Assert.Equal(["Amazing Grace", "Stille Nacht – Ære være"], breaks);
        Assert.Equal("Morning <service> & more", paragraphs[0].Value);

        // Chords and lyrics in the same fixed-width font, with the spaces kept.
        var chords = paragraphs.Single(p => p.Value == "G       C");
        Assert.Equal("Courier New", chords.Descendants(w + "rFonts").Single().Attribute(w + "ascii")!.Value);
        Assert.Equal("Courier New", paragraphs.Single(p => p.Value == "Amazing grace, how sweet the sound").Descendants(w + "rFonts").Single().Attribute(w + "ascii")!.Value);
        Assert.Contains("xml:space=\"preserve\"", xml, StringComparison.Ordinal);
        Assert.NotEmpty(chords.Descendants(w + "keepNext"));

        // Without chords the lyrics are in an ordinary font.
        using var plain = new MemoryStream();
        BookletWord.Write(plain, Booklet.Of("Morning service", new DateOnly(2027, 3, 7), "St. Example", Items(), withChords: false));
        plain.Position = 0;
        using var plainZip = new ZipArchive(plain, ZipArchiveMode.Read);
        using var plainReader = new StreamReader(plainZip.GetEntry("word/document.xml")!.Open(), Encoding.UTF8);
        var plainXml = plainReader.ReadToEnd();
        Assert.DoesNotContain("Courier New", plainXml, StringComparison.Ordinal);
        Assert.DoesNotContain("G       C", plainXml, StringComparison.Ordinal);
    }

    private static int Count(string text, string part) => text.Split(part).Length - 1;

    // The text as the PDF holds it: Windows-1252, in hexadecimal.
    private static string Hex(string text)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Convert.ToHexString(Encoding.GetEncoding(1252).GetBytes(text));
    }

    // The unpacked content of each page, in order.
    private static List<string> Contents(byte[] file)
    {
        var text = Encoding.Latin1.GetString(file);
        var pages = new List<string>();
        var at = 0;
        while ((at = text.IndexOf("/Filter /FlateDecode >>\nstream\n", at, StringComparison.Ordinal)) >= 0)
        {
            at += "/Filter /FlateDecode >>\nstream\n".Length;
            var end = text.IndexOf("\nendstream", at, StringComparison.Ordinal);
            using var packed = new ZLibStream(new MemoryStream(file, at, end - at), CompressionMode.Decompress);
            using var reader = new StreamReader(packed, Encoding.ASCII);
            pages.Add(reader.ReadToEnd());
        }

        return pages;
    }
}
