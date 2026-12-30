using System.Globalization;
using Cantibeam.Core.Lyrics;

namespace Cantibeam.Core.Schedules.Booklets;

/// <summary>How a line of a booklet looks.</summary>
public enum BookletStyle
{
    /// <summary>The name of the service or of a song, at the top of a page.</summary>
    Title,

    /// <summary>The small line under a title: the church and the day, or a song's writer and key.</summary>
    Subtitle,

    /// <summary>"Order of service", or the name of a verse or chorus.</summary>
    Heading,

    /// <summary>An item in the order of service.</summary>
    Item,

    /// <summary>A line of lyrics.</summary>
    Text,

    /// <summary>The chords above a line of lyrics.</summary>
    Chord,
}

/// <summary>One line of a booklet.</summary>
public sealed record BookletLine(string Text, BookletStyle Style);

/// <summary>A page of a booklet: groups of lines (a title, a verse) that are kept together where they fit.</summary>
public sealed record BookletPage(IReadOnlyList<IReadOnlyList<BookletLine>> Groups);

/// <summary>
/// A schedule as a booklet for musicians to print or pass on: the order of service on the first page, then every
/// song on a page of its own. With chords, lyrics and chords are in a fixed-width font, so each chord stays above
/// its syllable. <see cref="BookletPdf"/> and <see cref="BookletWord"/> write it as a file.
/// </summary>
public sealed record Booklet(string Title, bool WithChords, IReadOnlyList<BookletPage> Pages)
{
    /// <summary>Makes the booklet of a schedule. Texts the core adds ("Order of service") are in the current language.</summary>
    public static Booklet Of(string title, DateOnly date, string organisation, IEnumerable<ScheduleItem> items, bool withChords)
    {
        ArgumentNullException.ThrowIfNull(items);
        // The order of service slide repeats the list, so it is left out.
        var shown = items.Where(i => i is not OverviewItem).ToList();
        var day = date.ToString("D", CultureInfo.CurrentCulture);
        var front = new List<IReadOnlyList<BookletLine>>
        {
            new BookletLine[] { new(Clean(title), BookletStyle.Title), new(string.IsNullOrWhiteSpace(organisation) ? day : $"{Clean(organisation)} · {day}", BookletStyle.Subtitle) },
        };
        var order = new List<BookletLine> { new(CoreText.T("Order of service"), BookletStyle.Heading) };
        for (var i = 0; i < shown.Count; i++)
        {
            order.Add(new BookletLine(string.Create(CultureInfo.InvariantCulture, $"{i + 1}. {Clean(shown[i].Title)} ({ScheduleItemTypes.Of(shown[i].Kind).DisplayName()})"), BookletStyle.Item));
        }

        // Each item of the order is its own group: a long order runs on to the next page between two items.
        front.Add([order[0], .. order.Skip(1).Take(1)]);
        front.AddRange(order.Skip(2).Select(l => (IReadOnlyList<BookletLine>)[l]));
        var pages = new List<BookletPage> { new(front) };
        pages.AddRange(shown.OfType<SongItem>().Select(song => SongPage(song, withChords)));
        return new Booklet(Clean(title), withChords, pages);
    }

    /// <summary>A name for the file, without what a file name cannot hold: "2027-03-07 Morning service".</summary>
    public static string FileName(string title, DateOnly date)
    {
        var name = new string([.. (title ?? string.Empty).Select(c => char.IsControl(c) || "\\/:*?\"<>|".Contains(c, StringComparison.Ordinal) ? ' ' : c)]);
        name = string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return string.Create(CultureInfo.InvariantCulture, $"{date:yyyy-MM-dd} {(name.Length > 80 ? name[..80].TrimEnd() : name)}").TrimEnd(' ', '.');
    }

    private static BookletPage SongPage(SongItem item, bool withChords)
    {
        var song = item.Song;
        var facts = new List<string>();
        if (!string.IsNullOrWhiteSpace(song.Author))
        {
            facts.Add(Clean(song.Author));
        }

        if (!string.IsNullOrWhiteSpace(song.Ccli))
        {
            facts.Add("CCLI " + Clean(song.Ccli));
        }

        if (withChords && !string.IsNullOrWhiteSpace(song.Key))
        {
            facts.Add(CoreText.F("Key: {0}", Clean(song.Key)));
        }

        var head = new List<BookletLine> { new(Clean(item.Title), BookletStyle.Title) };
        if (facts.Count > 0)
        {
            head.Add(new BookletLine(string.Join(" · ", facts), BookletStyle.Subtitle));
        }

        var groups = new List<IReadOnlyList<BookletLine>> { head };
        foreach (var section in item.SectionsShown())
        {
            var lines = new List<BookletLine>();
            if (!string.IsNullOrWhiteSpace(section.Title))
            {
                lines.Add(new BookletLine(Clean(section.Title), BookletStyle.Heading));
            }

            for (var i = 0; i < section.Lines.Count; i++)
            {
                var chords = withChords ? section.LineChords.ElementAtOrDefault(i) : null;
                if (!string.IsNullOrWhiteSpace(chords))
                {
                    lines.Add(new BookletLine(Flat(chords).TrimEnd(), BookletStyle.Chord));
                }

                lines.Add(new BookletLine(Flat(InlineFormat.Strip(section.Lines[i])).TrimEnd(), BookletStyle.Text));
            }

            if (lines.Count > 0)
            {
                groups.Add(lines);
            }
        }

        return new BookletPage(groups);
    }

    // One line, without what neither file takes: tabs become spaces, other control characters go.
    private static string Flat(string text) =>
        new([.. text.Replace("\t", "    ", StringComparison.Ordinal).Where(c => !char.IsControl(c))]);

    private static string Clean(string? text) => string.Join(' ', Flat((text ?? string.Empty).ReplaceLineEndings(" ")).Split(' ', StringSplitOptions.RemoveEmptyEntries));
}
