using Cantibeam.Core;
using System.Text;
using System.Xml.Linq;
using Cantibeam.Core.Lyrics;
using Cantibeam.Core.Songs;

namespace Cantibeam.Import.Songs.Formats;

/// <summary>
/// ProPresenter 4, 5 and 6 documents (.pro4, .pro5, .pro6; XML). Slide groups become sections, the
/// first arrangement becomes the song order, and CCLI details come from the document attributes.
/// ProPresenter 7 uses a binary format and is not supported.
/// </summary>
public sealed class ProPresenterFormat : FileSongFormat
{
    public override string Key => "propresenter";

    public override string Name => "ProPresenter 4 / 5 / 6";

    public override string Hint => CoreText.T("Pick one or more ProPresenter .pro6, .pro5 or .pro4 files. ProPresenter 7 files cannot be read; export them as ProPresenter 6.");

    public override IReadOnlyList<string> Patterns { get; } = ["*.pro6", "*.pro5", "*.pro4"];

    protected override async Task<IReadOnlyList<Song>> ReadFileAsync(string path, CancellationToken cancellationToken)
    {
        var document = await ImportText.LoadXmlAsync(path, cancellationToken).ConfigureAwait(false);
        return [Parse(document, Path.GetFileNameWithoutExtension(path))];
    }

    public static Song Parse(XDocument document, string fileTitle)
    {
        ArgumentNullException.ThrowIfNull(document);
        var root = document.Root ?? throw new InvalidDataException(CoreText.T("The file is empty."));
        if (root.Name.LocalName != "RVPresentationDocument")
        {
            throw new InvalidDataException(CoreText.T("Not a ProPresenter document."));
        }

        string Attr(string name) => ((string?)root.Attribute(name))?.Trim() ?? string.Empty;
        var song = new Song
        {
            Title = Attr("CCLISongTitle") is { Length: > 0 } t ? t : fileTitle,
            Author = Attr("CCLIAuthor") is { Length: > 0 } a ? a : Attr("CCLIArtistCredits"),
            Copyright = string.Join(' ', new[] { Attr("CCLICopyrightYear"), Attr("CCLIPublisher") }.Where(s => s.Length > 0 && s != "0")),
            Ccli = Attr("CCLISongNumber") is "0" ? string.Empty : Attr("CCLISongNumber"),
            Publisher = Attr("CCLIPublisher"),
            Year = Attr("CCLICopyrightYear") is "0" ? string.Empty : Attr("CCLICopyrightYear"),
        };

        var sections = new List<(string Title, IEnumerable<string> Lines)>();
        var groupTitles = new Dictionary<string, string>(StringComparer.Ordinal);
        var used = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in root.Descendants().Where(e => e.Name.LocalName == "RVSlideGrouping"))
        {
            var lines = new List<string>();
            foreach (var slide in group.Descendants().Where(e => e.Name.LocalName == "RVDisplaySlide"))
            {
                if ((string?)slide.Attribute("enabled") == "0" || (string?)slide.Attribute("enabled") == "false")
                {
                    continue;
                }

                foreach (var element in slide.Descendants().Where(e => e.Name.LocalName == "RVTextElement"))
                {
                    lines.AddRange(TextOf(element).Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0));
                }
            }

            if (lines.Count == 0)
            {
                continue;
            }

            // Group names repeat ("Chorus" twice); keep them distinct so the order can refer to each.
            var name = ((string?)group.Attribute("name"))?.Trim() is { Length: > 0 } n ? n : $"Verse {sections.Count + 1}";
            used[name] = used.GetValueOrDefault(name) + 1;
            if (used[name] > 1)
            {
                name = $"{name} {used[name]}";
            }

            sections.Add((name, lines));
            if ((string?)group.Attribute("uuid") is { } uuid)
            {
                groupTitles[uuid] = name;
            }
        }

        song.Lyrics = ImportText.JoinSections(sections);

        // The first arrangement, if any, lists the groups in the order they are sung.
        var arrangement = root.Descendants().FirstOrDefault(e => e.Name.LocalName == "RVSongArrangement");
        if (arrangement is not null)
        {
            var order = arrangement.Descendants().Where(e => e.Name.LocalName == "NSString")
                .Select(e => groupTitles.GetValueOrDefault(e.Value.Trim()))
                .OfType<string>()
                .Select(LyricsParser.SequenceKey)
                .ToList();
            song.Sequence = string.Join(' ', order);
        }

        return song;
    }

    /// <summary>ProPresenter 6 stores PlainText (base64) and RTFData; versions 4 and 5 store RTFData as an attribute.</summary>
    private static string TextOf(XElement element)
    {
        var strings = element.Elements().Where(e => e.Name.LocalName == "NSString").ToList();
        if (strings.FirstOrDefault(e => (string?)e.Attribute("rvXMLIvarName") == "PlainText") is { } plain && Decode(plain.Value) is { Length: > 0 } text)
        {
            return text;
        }

        var rtf = strings.FirstOrDefault(e => (string?)e.Attribute("rvXMLIvarName") == "RTFData")?.Value ?? (string?)element.Attribute("RTFData");
        return rtf is null ? string.Empty : RtfText.ToPlainText(Decode(rtf));
    }

    private static string Decode(string base64)
    {
        try
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(base64.Trim())).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        }
        catch (FormatException)
        {
            return string.Empty;
        }
    }
}
