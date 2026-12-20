using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace Cantibeam.App.Services;

/// <summary>
/// Splits the slides of a PowerPoint file that change on a click (bullet points that appear one by one) into one
/// slide per click, so their pictures show the steps instead of everything at once. It works on the file itself, so
/// it does not matter whether PowerPoint or LibreOffice draws the slides afterwards.
/// </summary>
/// <remarks>
/// Only appearing and disappearing counts. Movement and changes of colour have no picture of their own, and effects
/// started by a click on a particular shape are left as they are: shown.
/// </remarks>
public static class PresentationBuilds
{
    /// <summary>A slide of the split file: the number it had, its step (0 when it has only one) and whether it is hidden.</summary>
    public sealed record Page(int Slide, int Step, bool IsHidden)
    {
        /// <summary>The name for its picture, from which <see cref="Core.Schedules.PresentationItem"/> makes the label: "003" or "003-2".</summary>
        public string Name => Step == 0 ? Slide.ToString("D3", CultureInfo.InvariantCulture) : string.Create(CultureInfo.InvariantCulture, $"{Slide:D3}-{Step}");
    }

    private const int MaxSteps = 100;

    private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace Types = "http://schemas.openxmlformats.org/package/2006/content-types";
    private static readonly XNamespace Mc = "http://schemas.openxmlformats.org/markup-compatibility/2006";

    private const string PresentationPart = "ppt/presentation.xml";
    private const string PresentationRels = "ppt/_rels/presentation.xml.rels";
    private const string SlideType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/slide";

    // What makes text visible; all of it goes for text that has not appeared yet.
    private static readonly HashSet<string> Paint =
        ["ln", "noFill", "solidFill", "gradFill", "blipFill", "pattFill", "grpFill", "effectLst", "effectDag", "highlight", "uLnTx", "uLn", "uFillTx", "uFill", "hlinkClick", "hlinkMouseOver"];

    /// <summary>A shape, or the paragraphs <paramref name="First"/> to <paramref name="Last"/> of its text.</summary>
    private sealed record Target(string Shape, int? First, int? Last);

    /// <summary>
    /// Writes <paramref name="source"/> (.pptx or .ppsx) to <paramref name="target"/> with its slides split, and returns
    /// what each slide there is. Returns null, and leaves no file, when no slide has steps or the file cannot be read so.
    /// </summary>
    public static IReadOnlyList<Page>? Split(string source, string target)
    {
        try
        {
            File.Copy(source, target, overwrite: true);
            File.SetAttributes(target, FileAttributes.Normal);
            using (var zip = ZipFile.Open(target, ZipArchiveMode.Update))
            {
                if (Split(zip) is { } pages)
                {
                    return pages;
                }
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or XmlException or IOException or UnauthorizedAccessException or FormatException or InvalidOperationException or NotSupportedException)
        {
            // A protected or unusual file: it is shown without steps, as PowerPoint itself converts it.
        }

        try
        {
            File.Delete(target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Goes with the folder it is in.
        }

        return null;
    }

    /// <summary>The slides of a .pptx or .ppsx file as they are; null when it cannot be read.</summary>
    public static IReadOnlyList<Page>? Slides(string path)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            return [.. SlideParts(zip).Select((part, i) => new Page(i + 1, 0, (string?)Read(zip, part)?.Root?.Attribute("show") is "0" or "false"))];
        }
        catch (Exception ex) when (IsUnreadable(ex))
        {
            return null;
        }
    }

    /// <summary>The names of the slides in the file, in the order they are shown.</summary>
    internal static IReadOnlyList<string> SlideParts(ZipArchive zip)
    {
        if (Read(zip, PresentationPart)?.Root?.Element(P + "sldIdLst") is not { } list || Read(zip, PresentationRels)?.Root is not { } links)
        {
            return [];
        }

        var parts = links.Elements(Rel + "Relationship").Where(r => (string?)r.Attribute("Type") == SlideType)
            .ToDictionary(r => (string)r.Attribute("Id")!, r => PartName((string)r.Attribute("Target")!), StringComparer.Ordinal);
        return [.. list.Elements(P + "sldId").Select(id => parts.GetValueOrDefault((string?)id.Attribute(R + "id") ?? string.Empty, string.Empty))];
    }

    /// <summary>What a protected, damaged or unusual file gives.</summary>
    internal static bool IsUnreadable(Exception ex) =>
        ex is InvalidDataException or XmlException or IOException or UnauthorizedAccessException or FormatException or InvalidOperationException or NotSupportedException or ArgumentException;

    private static List<Page>? Split(ZipArchive zip)
    {
        if (Read(zip, PresentationPart) is not { Root: { } presentation } presentationXml
            || Read(zip, PresentationRels) is not { Root: { } links } linksXml
            || Read(zip, "[Content_Types].xml") is not { Root: { } types } typesXml
            || presentation.Element(P + "sldIdLst") is not { } list)
        {
            return null;
        }

        var parts = links.Elements(Rel + "Relationship").Where(r => (string?)r.Attribute("Type") == SlideType)
            .ToDictionary(r => (string)r.Attribute("Id")!, r => PartName((string)r.Attribute("Target")!), StringComparer.Ordinal);
        var slides = list.Elements(P + "sldId").Select(id => (Id: id, Part: parts[(string)id.Attribute(R + "id")!])).ToList();
        var read = slides.Select(s => Read(zip, s.Part) ?? throw new InvalidDataException(s.Part)).ToList();
        var steps = read.Select(Steps).ToList();
        if (steps.All(s => s.Count == 1 && s[0].Count == 0))
        {
            return null;
        }

        var pages = new List<Page>();
        var nextId = slides.Max(s => (uint)s.Id.Attribute("id")!) + 1;
        var firstNumber = (int?)presentation.Attribute("firstSlideNum") ?? 1;
        for (var i = 0; i < slides.Count; i++)
        {
            var (id, part) = slides[i];
            FixNumber(read[i], firstNumber + i);
            var hidden = (string?)read[i].Root!.Attribute("show") is "0" or "false";
            var links1 = Read(zip, RelsOf(part));
            var after = id;
            for (var step = 0; step < steps[i].Count; step++)
            {
                var slide = new XDocument(read[i]);
                Hide(slide, steps[i][step]);
                slide.Root!.Element(P + "timing")?.Remove();
                pages.Add(new Page(i + 1, steps[i].Count == 1 ? 0 : step + 1, hidden));
                if (step == 0)
                {
                    Write(zip, part, slide);
                    continue;
                }

                var name = string.Create(CultureInfo.InvariantCulture, $"cantibeam{i + 1}_{step + 1}");
                var copy = $"ppt/slides/{name}.xml";
                Write(zip, copy, slide);
                if (links1 is not null)
                {
                    // Notes and comments belong to one slide only.
                    var own = new XDocument(links1);
                    own.Root!.Elements().Where(r => ((string?)r.Attribute("Type") ?? string.Empty) is var t && (t.EndsWith("/notesSlide", StringComparison.Ordinal) || t.EndsWith("/comments", StringComparison.Ordinal))).Remove();
                    Write(zip, RelsOf(copy), own);
                }

                types.Add(new XElement(Types + "Override", new XAttribute("PartName", "/" + copy), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.presentationml.slide+xml")));
                links.Add(new XElement(Rel + "Relationship", new XAttribute("Id", name), new XAttribute("Type", SlideType), new XAttribute("Target", $"slides/{name}.xml")));
                var entry = new XElement(P + "sldId", new XAttribute("id", nextId++), new XAttribute(R + "id", name));
                after.AddAfterSelf(entry);
                after = entry;
            }
        }

        // The sections list every slide, and would miss the new ones.
        presentation.Element(P + "extLst")?.Elements(P + "ext").Where(e => e.Elements().Any(s => s.Name.LocalName == "sectionLst")).Remove();
        if (presentation.Element(P + "extLst") is { HasElements: false } empty)
        {
            empty.Remove();
        }

        Write(zip, PresentationPart, presentationXml);
        Write(zip, PresentationRels, linksXml);
        Write(zip, "[Content_Types].xml", typesXml);
        return pages;
    }

    /// <summary>What is hidden at each step of a slide: before the first click, after it, and so on. One empty step for a still slide.</summary>
    private static List<HashSet<Target>> Steps(XDocument slide)
    {
        var sequence = slide.Root!.Element(P + "timing")?.Descendants(P + "cTn").FirstOrDefault(t => (string?)t.Attribute("nodeType") == "mainSeq");
        var groups = sequence?.Element(P + "childTnLst")?.Elements(P + "par").Take(MaxSteps).ToList() ?? [];
        var shapes = slide.Descendants().Where(e => e.Name.LocalName == "cNvPr").Select(e => (string?)e.Attribute("id")).ToHashSet();
        var changes = groups.Select(g => Changes(g).Where(c => shapes.Contains(c.Target.Shape)).ToList()).ToList();

        // Something that first appears is not there yet when the slide opens.
        var hidden = new HashSet<Target>();
        var seen = new HashSet<Target>();
        foreach (var (target, visible) in changes.SelectMany(c => c))
        {
            if (seen.Add(target) && visible)
            {
                hidden.Add(target);
            }
        }

        var steps = new List<HashSet<Target>> { new(hidden) };
        for (var i = 0; i < groups.Count; i++)
        {
            foreach (var (target, visible) in changes[i])
            {
                _ = visible ? hidden.Remove(target) : hidden.Add(target);
            }

            if (!groups[i].Descendants(P + "cTn").Any(t => (string?)t.Attribute("nodeType") == "clickEffect"))
            {
                steps[^1] = new(hidden); // Runs by itself as the slide opens.
            }
            else if (!hidden.SetEquals(steps[^1]))
            {
                steps.Add(new(hidden));
            }
        }

        return steps;
    }

    /// <summary>What a click makes visible or hides, in order.</summary>
    private static IEnumerable<(Target Target, bool Visible)> Changes(XElement group)
    {
        foreach (var set in group.Descendants(P + "set").Where(s => !s.Ancestors(P + "subTnLst").Any()))
        {
            var behaviour = set.Element(P + "cBhvr");
            if (behaviour?.Element(P + "attrNameLst")?.Element(P + "attrName")?.Value != "style.visibility"
                || behaviour.Element(P + "tgtEl")?.Element(P + "spTgt") is not { } shape
                || (string?)shape.Attribute("spid") is not { } id
                || (string?)set.Element(P + "to")?.Element(P + "strVal")?.Attribute("val") is not { } value)
            {
                continue;
            }

            // A part of a chart or diagram counts as the whole, which appears with its first part.
            var text = shape.Element(P + "txEl")?.Element(P + "pRg");
            yield return (new Target(id, (int?)text?.Attribute("st"), (int?)text?.Attribute("end")), value == "visible");
        }
    }

    private static void Hide(XDocument slide, HashSet<Target> hidden)
    {
        foreach (var target in hidden)
        {
            // An AlternateContent has the same shape twice, for new and old programs.
            foreach (var name in slide.Descendants().Where(e => e.Name.LocalName == "cNvPr" && (string?)e.Attribute("id") == target.Shape).ToList())
            {
                var shape = name.Parent!.Parent!;
                if (target.First is not { } first)
                {
                    shape.Remove();
                    continue;
                }

                foreach (var paragraph in shape.Elements(P + "txBody").Elements(A + "p").Skip(first).Take((target.Last ?? first) - first + 1))
                {
                    MakeInvisible(paragraph);
                }
            }
        }

        slide.Descendants(Mc + "AlternateContent").Where(c => c.Elements().All(e => !e.HasElements)).ToList().ForEach(c => c.Remove());
    }

    // The text stays, without colour: the other paragraphs keep their place and their number.
    private static void MakeInvisible(XElement paragraph)
    {
        var properties = paragraph.Element(A + "pPr");
        if (properties is null)
        {
            paragraph.AddFirst(properties = new XElement(A + "pPr"));
        }

        properties.Elements().Where(e => e.Name.LocalName is "buClr" or "buClrTx").Remove();
        var colour = new XElement(A + "buClr", new XElement(A + "srgbClr", new XAttribute("val", "FFFFFF"), new XElement(A + "alpha", new XAttribute("val", "0"))));
        if (properties.Elements().LastOrDefault(e => e.Name.LocalName is "lnSpc" or "spcBef" or "spcAft") is { } spacing)
        {
            spacing.AddAfterSelf(colour);
        }
        else
        {
            properties.AddFirst(colour);
        }

        properties.Element(A + "buBlip")?.ReplaceWith(new XElement(A + "buNone"));
        foreach (var run in paragraph.Descendants().Where(e => e.Name == A + "r" || e.Name == A + "fld" || e.Name == A + "br").ToList())
        {
            if (run.Element(A + "rPr") is null)
            {
                run.AddFirst(new XElement(A + "rPr"));
            }
        }

        foreach (var look in paragraph.Descendants().Where(e => e.Name == A + "rPr" || e.Name == A + "endParaRPr").ToList())
        {
            look.Elements().Where(e => Paint.Contains(e.Name.LocalName)).Remove();
            look.AddFirst(new XElement(A + "ln", new XElement(A + "noFill")), new XElement(A + "noFill"), new XElement(A + "effectLst"));
        }
    }

    // The steps would count as slides: write the number the slide has in the original.
    private static void FixNumber(XDocument slide, int number)
    {
        foreach (var field in slide.Descendants(A + "fld").Where(f => (string?)f.Attribute("type") == "slidenum").ToList())
        {
            field.ReplaceWith(new XElement(A + "r", field.Element(A + "rPr"), new XElement(A + "t", number)));
        }
    }

    private static string PartName(string target) => target.StartsWith('/') ? target[1..] : "ppt/" + target;

    internal static string RelsOf(string part) => part.Insert(part.LastIndexOf('/') + 1, "_rels/") + ".rels";

    internal static XDocument? Read(ZipArchive zip, string name)
    {
        if (zip.GetEntry(name) is not { } entry)
        {
            return null;
        }

        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream); // Refuses a DTD.
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }

    private static void Write(ZipArchive zip, string name, XDocument content)
    {
        zip.GetEntry(name)?.Delete();
        using var stream = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
        content.Save(stream, SaveOptions.DisableFormatting);
    }
}
