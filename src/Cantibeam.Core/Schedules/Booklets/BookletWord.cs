using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;

namespace Cantibeam.Core.Schedules.Booklets;

/// <summary>
/// Writes a <see cref="Booklet"/> as a Word file (.docx) on A4, to change before printing: every song starts on a
/// new page, and a verse is kept together on a page where it fits.
/// </summary>
public static class BookletWord
{
    private const string Types = """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/><Override PartName="/docProps/core.xml" ContentType="application/vnd.openxmlformats-package.core-properties+xml"/></Types>
        """;

    private const string Relations = """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/><Relationship Id="rId2" Type="http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties" Target="docProps/core.xml"/></Relationships>
        """;

    /// <summary>Writes the booklet to <paramref name="output"/>.</summary>
    public static void Write(Stream output, Booklet booklet)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(booklet);
        var body = new StringBuilder();
        for (var p = 0; p < booklet.Pages.Count; p++)
        {
            var groups = booklet.Pages[p].Groups;
            for (var g = 0; g < groups.Count; g++)
            {
                for (var i = 0; i < groups[g].Count; i++)
                {
                    var line = groups[g][i];
                    var last = i == groups[g].Count - 1;
                    Paragraph(body, line, booklet.WithChords,
                        newPage: p > 0 && g == 0 && i == 0,
                        // A group stays on one page, and a song's title stays with its first verse.
                        keepWithNext: !last || (g == 0 && groups.Count > 1),
                        after: line.Style == BookletStyle.Item ? 40 : last ? 160 : line.Style == BookletStyle.Subtitle ? 120 : 0,
                        before: line.Style == BookletStyle.Chord && i > 0 ? 60 : 0);
                }
            }
        }

        var document = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
                       + "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>" + body
                       + "<w:sectPr><w:pgSz w:w=\"11906\" w:h=\"16838\"/><w:pgMar w:top=\"1134\" w:right=\"1134\" w:bottom=\"1134\" w:left=\"1134\" w:header=\"708\" w:footer=\"708\" w:gutter=\"0\"/></w:sectPr>"
                       + "</w:body></w:document>";
        var core = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
                   + "<cp:coreProperties xmlns:cp=\"http://schemas.openxmlformats.org/package/2006/metadata/core-properties\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\">"
                   + $"<dc:title>{Xml(booklet.Title)}</dc:title><dc:creator>Cantibeam</dc:creator></cp:coreProperties>";

        // A zip file is written from its start to its end, also to a stream that cannot go back.
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        Add(zip, "[Content_Types].xml", Types);
        Add(zip, "_rels/.rels", Relations);
        Add(zip, "word/document.xml", document);
        Add(zip, "docProps/core.xml", core);
    }

    private static void Paragraph(StringBuilder body, BookletLine line, bool mono, bool newPage, bool keepWithNext, int after, int before)
    {
        // Sizes in half points. With chords the lyrics are in the same fixed-width font as the chords.
        var (font, size, bold) = line.Style switch
        {
            BookletStyle.Title => ("Calibri", 40, true),
            BookletStyle.Subtitle => ("Calibri", 20, false),
            BookletStyle.Heading => ("Calibri", 22, true),
            BookletStyle.Chord => ("Courier New", 21, true),
            BookletStyle.Item => ("Calibri", 24, false),
            _ => mono ? ("Courier New", 21, false) : ("Calibri", 24, false),
        };
        body.Append("<w:p><w:pPr>");
        body.Append(keepWithNext ? "<w:keepNext/>" : null).Append("<w:keepLines/>").Append(newPage ? "<w:pageBreakBefore/>" : null);
        body.Append(CultureInfo.InvariantCulture, $"<w:spacing w:before=\"{(line.Style == BookletStyle.Heading ? 120 : before)}\" w:after=\"{after}\" w:line=\"240\" w:lineRule=\"auto\"/>");
        body.Append("</w:pPr><w:r><w:rPr>");
        body.Append(CultureInfo.InvariantCulture, $"<w:rFonts w:ascii=\"{font}\" w:hAnsi=\"{font}\" w:cs=\"{font}\"/>{(bold ? "<w:b/>" : null)}<w:sz w:val=\"{size}\"/><w:szCs w:val=\"{size}\"/>");
        body.Append("</w:rPr><w:t xml:space=\"preserve\">").Append(Xml(line.Text)).Append("</w:t></w:r></w:p>");
    }

    private static void Add(ZipArchive zip, string name, string text)
    {
        using var entry = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
        entry.Write(new UTF8Encoding(false).GetBytes(text.Replace("\r\n", "\n", StringComparison.Ordinal).Trim()));
    }

    // XML takes no control characters and no half of a surrogate pair.
    private static string Xml(string text)
    {
        var clean = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                clean.Append(c).Append(text[++i]);
            }
            else if (!char.IsSurrogate(c) && !char.IsControl(c) && c is not ('\ufffe' or '\uffff'))
            {
                clean.Append(c);
            }
        }

        return SecurityElement.Escape(clean.ToString());
    }
}
