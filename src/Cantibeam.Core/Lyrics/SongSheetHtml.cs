using System.Net;
using System.Text;

namespace Cantibeam.Core.Lyrics;

/// <summary>
/// Renders song sheets as a self-contained, printable HTML page. Each chord sits in a block above
/// the lyric text that follows it, so chords stay over the right syllable in any font or script.
/// All song text is HTML-encoded.
/// </summary>
public static class SongSheetHtml
{
    private const string Style = """
        :root { color-scheme: light; }
        body { font-family: "Segoe UI", Arial, "Noto Sans", sans-serif; color: #1f2328; margin: 0; padding: 24px; }
        .song { max-width: 760px; margin: 0 auto 48px; }
        h1 { font-size: 24px; margin: 0 0 4px; }
        .details { color: #6b7280; font-size: 14px; margin-bottom: 18px; }
        .section { break-inside: avoid; margin-bottom: 16px; }
        h2 { font-size: 15px; margin: 0 0 4px; }
        .line { white-space: pre-wrap; font-size: 16px; line-height: 1.25; min-height: 1.25em; }
        .seg { display: inline-block; vertical-align: bottom; white-space: pre; }
        .chord { display: block; color: #3b5bdb; font-weight: 600; font-size: 14px; padding-right: .35em; min-height: 1.2em; }
        .copyright { color: #6b7280; font-size: 12px; margin-top: 18px; border-top: 1px solid #e5e7eb; padding-top: 6px; }
        .toolbar { position: sticky; top: 0; text-align: right; margin: -24px -24px 12px; padding: 10px 24px; background: #f6f7f9; border-bottom: 1px solid #e5e7eb; }
        .toolbar button { font: inherit; padding: 6px 16px; border-radius: 6px; border: 0; background: #3b5bdb; color: #fff; cursor: pointer; }
        @media print {
          @page { size: A4; margin: 16mm; }
          body { padding: 0; }
          .toolbar { display: none; }
          .song { max-width: none; margin: 0; break-after: page; }
          .song:last-child { break-after: auto; }
        }
        """;

    public static string Render(IReadOnlyList<SongSheet> sheets, string? title = null)
    {
        ArgumentNullException.ThrowIfNull(sheets);
        var html = new StringBuilder(8192);
        html.Append("<!DOCTYPE html>\n<html><head><meta charset=\"utf-8\">");
        html.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        html.Append("<title>").Append(Encode(title ?? (sheets.Count == 1 ? sheets[0].Song.Title : "Song sheets"))).Append("</title>");
        html.Append("<style>").Append(Style).Append("</style></head><body>\n");
        html.Append("<div class=\"toolbar\"><button onclick=\"window.print()\">Print</button></div>\n");
        foreach (var sheet in sheets)
        {
            AppendSong(html, sheet);
        }

        html.Append("</body></html>\n");
        return html.ToString();
    }

    private static void AppendSong(StringBuilder html, SongSheet sheet)
    {
        var song = sheet.Song;
        html.Append("<article class=\"song\" dir=\"auto\"><h1>").Append(Encode(song.Title)).Append("</h1>");
        var details = new List<string>();
        if (!string.IsNullOrWhiteSpace(song.Author))
        {
            details.Add(song.Author.Trim());
        }

        if (sheet.Key.Length > 0)
        {
            details.Add("Key: " + sheet.Key);
        }

        if (!string.IsNullOrWhiteSpace(song.Capo))
        {
            details.Add("Capo: " + song.Capo.Trim());
        }

        if (details.Count > 0)
        {
            html.Append("<div class=\"details\">").Append(Encode(string.Join("  ·  ", details))).Append("</div>");
        }

        foreach (var section in sheet.Sections)
        {
            html.Append("\n<section class=\"section\">");
            if (section.Title.Length > 0)
            {
                html.Append("<h2>").Append(Encode(section.Title)).Append("</h2>");
            }

            foreach (var line in section.Lines)
            {
                html.Append("<div class=\"line\" dir=\"auto\">");
                AppendLine(html, line);
                html.Append("</div>");
            }

            html.Append("</section>");
        }

        var footer = new List<string>();
        if (!string.IsNullOrWhiteSpace(song.Copyright))
        {
            var copyright = song.Copyright.Trim();
            footer.Add(copyright.StartsWith('©') ? copyright : "© " + copyright);
        }

        if (!string.IsNullOrWhiteSpace(song.Ccli))
        {
            footer.Add("CCLI " + song.Ccli.Trim());
        }

        if (footer.Count > 0)
        {
            html.Append("\n<div class=\"copyright\">").Append(Encode(string.Join("  ·  ", footer))).Append("</div>");
        }

        html.Append("</article>\n");
    }

    /// <summary>Splits the lyric at each chord's column into segments with the chord above.</summary>
    internal static void AppendLine(StringBuilder html, SheetLine line)
    {
        var chords = Tokens(line.Chords).ToList();
        if (chords.Count == 0)
        {
            html.Append(Encode(line.Lyrics.Length == 0 ? " " : line.Lyrics));
            return;
        }

        // Past the end of the lyric, columns count as spaces.
        var lyric = line.Lyrics.PadRight(chords[^1].Column + 1);
        if (chords[0].Column > 0)
        {
            Segment(html, string.Empty, lyric[..chords[0].Column]);
        }

        for (var i = 0; i < chords.Count; i++)
        {
            var start = chords[i].Column;
            var end = i + 1 < chords.Count ? chords[i + 1].Column : lyric.Length;
            Segment(html, chords[i].Text, lyric[start..end]);
        }
    }

    private static void Segment(StringBuilder html, string chord, string text) =>
        html.Append("<span class=\"seg\"><span class=\"chord\">").Append(Encode(chord))
            .Append("</span>").Append(Encode(text)).Append("</span>");

    private static IEnumerable<(int Column, string Text)> Tokens(string line)
    {
        var i = 0;
        while (i < line.Length)
        {
            if (char.IsWhiteSpace(line[i]))
            {
                i++;
                continue;
            }

            var start = i;
            while (i < line.Length && !char.IsWhiteSpace(line[i]))
            {
                i++;
            }

            yield return (start, line[start..i]);
        }
    }

    private static string Encode(string text) => WebUtility.HtmlEncode(text);
}
