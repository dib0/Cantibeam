using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace Cantibeam.App.Services;

/// <summary>Reads the speaker notes of a .pptx or .ppsx file.</summary>
public static class PresentationNotes
{
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";

    /// <summary>The notes by slide number (from 1), for the slides that have them; empty when the file cannot be read.</summary>
    public static Dictionary<int, string> Read(string path)
    {
        var notes = new Dictionary<int, string>();
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); // PowerPoint may have it open.
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            var slides = PresentationBuilds.SlideParts(zip);
            for (var i = 0; i < slides.Count; i++)
            {
                var link = slides[i].Length == 0 ? null : PresentationBuilds.Read(zip, PresentationBuilds.RelsOf(slides[i]))?.Root?.Elements()
                    .FirstOrDefault(r => ((string?)r.Attribute("Type"))?.EndsWith("/notesSlide", StringComparison.Ordinal) == true);
                if ((string?)link?.Attribute("Target") is { } target && PresentationBuilds.Read(zip, Resolve(slides[i], target)) is { } page && Text(page) is { Length: > 0 } text)
                {
                    notes[i + 1] = text;
                }
            }
        }
        catch (Exception ex) when (PresentationBuilds.IsUnreadable(ex))
        {
            // What was read so far; the slides themselves do not need it.
        }

        return notes;
    }

    // The notes page also has a picture of the slide, its number and a date; the text is in the "body" placeholder.
    private static string Text(XDocument page)
    {
        var body = page.Descendants(P + "sp").Where(s => (string?)s.Descendants(P + "ph").FirstOrDefault()?.Attribute("type") == "body");
        return string.Join('\n', body.Elements(P + "txBody").Elements(A + "p").Select(Paragraph)).Trim();
    }

    private static string Paragraph(XElement paragraph)
    {
        var text = new StringBuilder();
        foreach (var part in paragraph.Elements())
        {
            text.Append(part.Name == A + "br" ? "\n" : (string?)part.Element(A + "t"));
        }

        return text.ToString().TrimEnd();
    }

    // "../notesSlides/notesSlide1.xml" as seen from "ppt/slides/slide1.xml".
    private static string Resolve(string from, string target) =>
        new Uri(new Uri("http://package/" + from), target).AbsolutePath.TrimStart('/');
}
