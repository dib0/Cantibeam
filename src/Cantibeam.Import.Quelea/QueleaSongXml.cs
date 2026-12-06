using System.Xml.Linq;
using Cantibeam.Core.Songs;

namespace Cantibeam.Import.Quelea;

/// <summary>Quelea's song XML, as found in schedules (.qsch) and song packs (.qsp).</summary>
public static class QueleaSongXml
{
    public static Song Parse(XElement e)
    {
        ArgumentNullException.ThrowIfNull(e);
        var song = new Song
        {
            Title = Text(e, "title"),
            Author = Text(e, "author"),
            Ccli = Text(e, "ccli"),
            Copyright = Text(e, "copyright"),
            Year = Text(e, "year"),
            Publisher = Text(e, "publisher"),
            Key = Text(e, "key"),
            Capo = Text(e, "capo"),
            Notes = Text(e, "notes"),
            Sequence = Text(e, "sequence"),
        };

        // Lyrics are stored as sections: <section title=".."><theme>..</theme><lyrics>lines</lyrics></section>.
        var sections = new List<string>();
        foreach (var section in e.Element("lyrics")?.Elements("section") ?? [])
        {
            var title = (string?)section.Attribute("title") ?? string.Empty;
            var lines = (section.Element("lyrics")?.Value ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n');
            sections.Add(string.IsNullOrWhiteSpace(title) ? lines : $"{title}\n{lines}");
        }

        song.Lyrics = string.Join("\n\n", sections);

        var options = e.Element("translationoptions");
        if (options is not null)
        {
            var langs = options.Elements("lang").ToArray();
            var lyrics = options.Elements("lyrics").ToArray();
            for (var i = 0; i < Math.Min(langs.Length, lyrics.Length); i++)
            {
                song.Translations[langs[i].Value] = lyrics[i].Value;
            }
        }

        return song;
    }

    private static string Text(XElement e, string name) => e.Element(name)?.Value ?? string.Empty;
}
