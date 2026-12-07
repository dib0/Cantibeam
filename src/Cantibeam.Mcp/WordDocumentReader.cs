using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Cantibeam.Core.Security;

namespace Cantibeam.Mcp;

/// <summary>
/// Reads the text of a Word document (.docx) as simple Markdown: headings get #, list paragraphs get -,
/// table rows are cells separated by |. Enough for an assistant to read an order of service.
/// </summary>
public static class WordDocumentReader
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    private static readonly ArchiveLimits Limits = new() { MaxEntryBytes = 64L * 1024 * 1024, MaxTotalBytes = 256L * 1024 * 1024 };

    /// <summary>Longest text returned, in characters; longer documents are cut off with a note.</summary>
    public const int MaxCharacters = 200_000;

    public static async Task<string> ReadAsync(string path, CancellationToken cancellationToken = default)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 81920, useAsync: true);
        return await ReadAsync(file, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<string> ReadAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var body = zip.GetEntry("word/document.xml") ?? throw new InvalidDataException("This is not a Word document: word/document.xml is missing.");
        var document = await LoadAsync(body, cancellationToken).ConfigureAwait(false);
        var headingLevels = zip.GetEntry("word/styles.xml") is { } styles
            ? HeadingLevels(await LoadAsync(styles, cancellationToken).ConfigureAwait(false))
            : new Dictionary<string, int>(StringComparer.Ordinal);

        var text = new StringBuilder();
        var root = document.Root?.Element(W + "body");
        if (root is not null)
        {
            WriteBlocks(root, headingLevels, text);
        }

        var result = text.ToString().Trim();
        return result.Length <= MaxCharacters ? result : result[..MaxCharacters] + "\n\n[The document is longer; the rest was left out.]";
    }

    private static async Task<XDocument> LoadAsync(ZipArchiveEntry entry, CancellationToken cancellationToken)
    {
        SafeArchive.ValidateEntry(entry, Limits);
        await using var stream = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await SafeXml.LoadAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Style ids are translated per language (Heading1, Kop1, ...), the built-in names are not ("heading 1").</summary>
    private static Dictionary<string, int> HeadingLevels(XDocument styles)
    {
        var levels = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var style in styles.Descendants(W + "style"))
        {
            var id = (string?)style.Attribute(W + "styleId");
            var name = ((string?)style.Element(W + "name")?.Attribute(W + "val"))?.ToLowerInvariant();
            if (id is null || name is null)
            {
                continue;
            }

            if (name == "title")
            {
                levels[id] = 1;
            }
            else if (name.StartsWith("heading ", StringComparison.Ordinal) && int.TryParse(name.AsSpan(8), out var level) && level is >= 1 and <= 6)
            {
                levels[id] = level;
            }
        }

        return levels;
    }

    private static void WriteBlocks(XElement container, Dictionary<string, int> headingLevels, StringBuilder text)
    {
        foreach (var block in container.Elements())
        {
            if (block.Name == W + "p")
            {
                WriteParagraph(block, headingLevels, text);
            }
            else if (block.Name == W + "tbl")
            {
                foreach (var row in block.Elements(W + "tr"))
                {
                    var cells = row.Elements(W + "tc").Select(cell => string.Join(" ", cell.Elements(W + "p").Select(ParagraphText).Where(t => t.Length > 0)));
                    text.Append("| ").Append(string.Join(" | ", cells)).AppendLine(" |");
                }

                text.AppendLine();
            }
            else if (block.Name == W + "sdt")
            {
                // Content controls (also used for the table of contents) wrap ordinary paragraphs.
                if (block.Element(W + "sdtContent") is { } content)
                {
                    WriteBlocks(content, headingLevels, text);
                }
            }
        }
    }

    private static void WriteParagraph(XElement paragraph, Dictionary<string, int> headingLevels, StringBuilder text)
    {
        var line = ParagraphText(paragraph);
        if (line.Length == 0)
        {
            text.AppendLine();
            return;
        }

        var properties = paragraph.Element(W + "pPr");
        var styleId = (string?)properties?.Element(W + "pStyle")?.Attribute(W + "val");
        if (styleId is not null && headingLevels.TryGetValue(styleId, out var level))
        {
            text.Append('#', level).Append(' ');
        }
        else if (properties?.Element(W + "numPr") is not null)
        {
            text.Append("- ");
        }

        text.AppendLine(line);
    }

    private static string ParagraphText(XElement paragraph)
    {
        var text = new StringBuilder();
        // Paragraph properties also hold w:tab elements (tab stops), which are not text.
        foreach (var element in paragraph.Elements().Where(e => e.Name != W + "pPr").SelectMany(e => e.DescendantsAndSelf()))
        {
            if (element.Name == W + "t")
            {
                text.Append(element.Value);
            }
            else if (element.Name == W + "tab")
            {
                text.Append('\t');
            }
            else if (element.Name == W + "br" || element.Name == W + "cr")
            {
                text.Append('\n');
            }
        }

        return text.ToString().TrimEnd();
    }
}
