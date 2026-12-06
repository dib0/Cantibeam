using System.Globalization;
using System.Text;
using System.Xml;

namespace Cantibeam.Core.Bible;

/// <summary>
/// Streams Bible XML files into memory. Supports the formats Quelea accepts: Zefania
/// (XMLBIBLE/BIBLEBOOK/CHAPTER/VERS), the short b/c/v form, and OSIS (div type=book).
/// External entities and DTDs are refused.
/// </summary>
public static class BibleLoader
{
    /// <summary>Hard cap per file so a hostile or corrupt file cannot exhaust memory.</summary>
    public const long MaxFileBytes = 64L * 1024 * 1024;

    public static async Task<Bible> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            throw new FileNotFoundException("Bible file not found.", path);
        }

        if (info.Length > MaxFileBytes)
        {
            throw new InvalidDataException($"Bible file is larger than {MaxFileBytes / (1024 * 1024)} MB.");
        }

        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        return await LoadAsync(stream, path, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<Bible> LoadAsync(Stream stream, string sourcePath, CancellationToken cancellationToken = default)
    {
        var settings = new XmlReaderSettings
        {
            Async = true,
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            IgnoreWhitespace = true,
            MaxCharactersFromEntities = 0,
        };

        using var reader = XmlReader.Create(stream, settings);
        string? bibleName = null;
        var books = new List<BibleBook>(66);
        var chapters = new List<BibleChapter>();
        var verses = new List<BibleVerse>();
        var text = new StringBuilder();
        (int Number, string Name, string Short)? book = null;
        int? chapter = null;
        int? verse = null;
        var verseDepth = -1;
        var ignoreDepth = -1;
        var infoDepth = -1;
        var inTitle = false;
        var autoBook = 0;

        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (reader.NodeType)
            {
                case XmlNodeType.Element:
                {
                    if (ignoreDepth >= 0)
                    {
                        break;
                    }

                    var name = reader.LocalName.ToLowerInvariant();
                    if (verse is not null)
                    {
                        // Nested markup inside a verse: keep styled text, drop notes and cross references.
                        if (name is "note" or "dl" or "gr" or "xref" or "rf" && !reader.IsEmptyElement)
                        {
                            ignoreDepth = reader.Depth;
                        }

                        break;
                    }

                    if (infoDepth >= 0)
                    {
                        inTitle = name == "title" && bibleName is null;
                        break;
                    }

                    if (bibleName is null && name is "xmlbible" or "bible")
                    {
                        bibleName = reader.GetAttribute("biblename") ?? reader.GetAttribute("name");
                    }
                    else if (IsBook(reader, name))
                    {
                        FinishBook();
                        autoBook++;
                        var number = ParseInt(reader.GetAttribute("bnumber") ?? reader.GetAttribute("number") ?? reader.GetAttribute("id")) ?? autoBook;
                        autoBook = number;
                        var bookName = reader.GetAttribute("bname") ?? reader.GetAttribute("n") ?? reader.GetAttribute("name")
                            ?? BookNames.English(number);
                        var shortName = reader.GetAttribute("bsname") ?? bookName;
                        book = (number, bookName, shortName);
                    }
                    else if (name is "chapter" or "c")
                    {
                        FinishChapter();
                        chapter = ParseInt(reader.GetAttribute("cnumber") ?? reader.GetAttribute("number") ?? reader.GetAttribute("n")
                            ?? LastNumber(reader.GetAttribute("osisID"))) ?? chapters.Count + 1;
                        book ??= (++autoBook, BookNames.English(autoBook), BookNames.English(autoBook));
                    }
                    else if (name is "vers" or "verse" or "v")
                    {
                        if (reader.IsEmptyElement)
                        {
                            break;
                        }

                        verse = ParseInt(reader.GetAttribute("vnumber") ?? reader.GetAttribute("number") ?? reader.GetAttribute("n")
                            ?? LastNumber(reader.GetAttribute("osisID"))) ?? verses.Count + 1;
                        verseDepth = reader.Depth;
                        text.Clear();
                    }
                    else if (name == "information" && !reader.IsEmptyElement)
                    {
                        infoDepth = reader.Depth;
                    }
                    else if (name is "caption" or "header" && !reader.IsEmptyElement)
                    {
                        ignoreDepth = reader.Depth;
                    }

                    break;
                }

                case XmlNodeType.Text:
                case XmlNodeType.CDATA:
                case XmlNodeType.SignificantWhitespace:
                    if (ignoreDepth >= 0)
                    {
                        break;
                    }

                    if (verse is not null)
                    {
                        text.Append(reader.Value);
                    }
                    else if (inTitle)
                    {
                        bibleName = reader.Value.Trim();
                        inTitle = false;
                    }

                    break;
                case XmlNodeType.EndElement:
                    if (ignoreDepth >= 0)
                    {
                        if (reader.Depth == ignoreDepth)
                        {
                            ignoreDepth = -1;
                        }

                        break;
                    }

                    if (infoDepth >= 0)
                    {
                        if (reader.Depth == infoDepth)
                        {
                            infoDepth = -1;
                        }

                        inTitle = false;
                        break;
                    }

                    if (verse is not null)
                    {
                        if (reader.Depth == verseDepth)
                        {
                            FinishVerse();
                        }
                    }
                    else if (reader.LocalName.Equals("chapter", StringComparison.OrdinalIgnoreCase) || reader.LocalName == "c")
                    {
                        FinishChapter();
                    }
                    else if (IsBookEnd(reader.LocalName))
                    {
                        FinishBook();
                    }

                    break;
            }
        }

        FinishBook();
        books.Sort((a, b) => a.Number.CompareTo(b.Number));
        var fallbackName = Path.GetFileNameWithoutExtension(sourcePath);
        return new Bible(string.IsNullOrWhiteSpace(bibleName) ? fallbackName : bibleName.Trim(), sourcePath, books);

        void FinishVerse()
        {
            if (verse is int v)
            {
                verses.Add(new BibleVerse(v, NormaliseWhitespace(text)));
            }

            verse = null;
            verseDepth = -1;
        }

        void FinishChapter()
        {
            if (chapter is int c && verses.Count > 0)
            {
                chapters.Add(new BibleChapter(c, verses.ToArray()));
            }

            verses.Clear();
            chapter = null;
        }

        void FinishBook()
        {
            FinishChapter();
            if (book is { } b && chapters.Count > 0)
            {
                chapters.Sort((x, y) => x.Number.CompareTo(y.Number));
                books.Add(new BibleBook(b.Number, b.Name, b.Short, chapters.ToArray()));
            }

            chapters.Clear();
            book = null;
        }
    }

    private static bool IsBook(XmlReader reader, string name) =>
        name is "biblebook" or "b" or "book"
        || (name == "div" && string.Equals(reader.GetAttribute("type"), "book", StringComparison.OrdinalIgnoreCase));

    private static bool IsBookEnd(string localName) =>
        localName.Equals("biblebook", StringComparison.OrdinalIgnoreCase) || localName == "b"
        || localName.Equals("book", StringComparison.OrdinalIgnoreCase);

    private static int? ParseInt(string? s) =>
        int.TryParse(s?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;

    private static string? LastNumber(string? osisId)
    {
        if (string.IsNullOrEmpty(osisId))
        {
            return null;
        }

        var dot = osisId.LastIndexOf('.');
        return dot >= 0 ? osisId[(dot + 1)..] : osisId;
    }

    private static string NormaliseWhitespace(StringBuilder sb)
    {
        var result = new StringBuilder(sb.Length);
        var space = false;
        for (var i = 0; i < sb.Length; i++)
        {
            var c = sb[i];
            if (char.IsWhiteSpace(c))
            {
                space = result.Length > 0;
                continue;
            }

            if (space)
            {
                result.Append(' ');
                space = false;
            }

            result.Append(c);
        }

        return result.ToString();
    }
}
