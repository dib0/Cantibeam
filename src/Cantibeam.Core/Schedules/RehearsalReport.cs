using System.Globalization;
using System.Text;
using Cantibeam.Core.Lyrics;

namespace Cantibeam.Core.Schedules;

/// <summary>How long an item took in a rehearsal, and how many of its slides were shown.</summary>
public sealed record RehearsalTime(ScheduleItem Item, TimeSpan Time, int SlidesShown, int SlideCount)
{
    public bool WasReached => SlidesShown > 0;
}

/// <summary>A slide whose text does not fit on the projector even at the smallest font size.</summary>
public sealed record OverflowingSlide(ScheduleItem Item, int Index, string Label);

/// <summary>
/// What a rehearsal found, beyond the pre-service check: slides whose text does not fit, songs without a CCLI number,
/// chosen verses a song does not have; and the time each item took. Pure, so it can be tested without a screen.
/// </summary>
public static class RehearsalReport
{
    // Words a song's copyright uses for having none, in the languages Cantibeam speaks.
    private static readonly string[] PublicDomain = ["public domain", "publiek domein", "gemeinfrei", "domaine public", "dominio público", "dominio publico"];

    /// <summary>The findings of the pre-service check, then those of the rehearsal; errors first.</summary>
    public static IReadOnlyList<CheckFinding> Findings(IReadOnlyList<ScheduleItem> items, IReadOnlyList<OverflowingSlide> overflowing, IReadOnlyList<CheckFinding> serviceCheck)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(overflowing);
        ArgumentNullException.ThrowIfNull(serviceCheck);
        var findings = new List<CheckFinding>(serviceCheck);
        foreach (var group in overflowing.GroupBy(o => o.Item))
        {
            var labels = string.Join(", ", group.Select(o => string.IsNullOrWhiteSpace(o.Label) ? (o.Index + 1).ToString(CultureInfo.CurrentCulture) : o.Label));
            findings.Add(new(CheckLevel.Warning, CoreText.F("{0}: the text of {1} does not fit on the projector, even at the smallest font size. Split the slide or shorten the text.", group.Key.Title, labels), group.Key));
        }

        foreach (var song in items.OfType<SongItem>())
        {
            if (string.IsNullOrWhiteSpace(song.Song.Ccli) && !IsPublicDomain(song.Song.Copyright))
            {
                findings.Add(new(CheckLevel.Warning, CoreText.F("{0}: has no CCLI song number, so it is not counted in the CCLI report.", song.Song.Title), song));
            }

            if (VerseSelection.Parse(song.Verses) is { } chosen)
            {
                var available = VerseSelection.Available(song.Song.GetSectionsInSequence());
                var lacking = chosen.Where(v => !available.Contains(v)).ToList();
                if (lacking.Count > 0)
                {
                    findings.Add(new(CheckLevel.Warning, CoreText.F("{0}: the song has no verse {1}.", song.Song.Title, VerseSelection.Format(lacking)), song));
                }
            }
        }

        return [.. findings.Where(f => f.Level == CheckLevel.Error), .. findings.Where(f => f.Level != CheckLevel.Error)];
    }

    public static bool IsPublicDomain(string? copyright) =>
        !string.IsNullOrWhiteSpace(copyright) && PublicDomain.Any(p => copyright.Contains(p, StringComparison.OrdinalIgnoreCase));

    /// <summary>"1:02:15" or "3:10".</summary>
    public static string Duration(TimeSpan time) => time.TotalHours >= 1
        ? time.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
        : time.ToString(@"m\:ss", CultureInfo.InvariantCulture);

    /// <summary>The report as plain text, to copy into an e-mail or keep with the service.</summary>
    public static string Text(string title, DateTime when, IReadOnlyList<RehearsalTime> times, IReadOnlyList<CheckFinding> findings)
    {
        ArgumentNullException.ThrowIfNull(times);
        ArgumentNullException.ThrowIfNull(findings);
        var text = new StringBuilder();
        text.AppendLine(CoreText.F("Rehearsal of {0}, {1}", string.IsNullOrWhiteSpace(title) ? CoreText.T("the service") : title, when.ToString("g", CultureInfo.CurrentCulture)));
        text.AppendLine();
        var total = times.Aggregate(TimeSpan.Zero, (sum, t) => sum + t.Time);
        var skipped = times.Count(t => !t.WasReached);
        text.AppendLine(skipped == 0
            ? CoreText.F("Total time: {0} for {1} items.", Duration(total), times.Count)
            : CoreText.F("Total time: {0} for {1} items, of which {2} not reached.", Duration(total), times.Count, skipped));
        foreach (var time in times)
        {
            text.Append("  ").Append(Duration(time.Time).PadLeft(7)).Append("  ").Append(time.Item.Title);
            if (!time.WasReached)
            {
                text.Append("  (").Append(CoreText.T("not reached")).Append(')');
            }
            else if (time.SlidesShown < time.SlideCount)
            {
                text.Append("  (").Append(CoreText.F("{0} of {1} slides", time.SlidesShown, time.SlideCount)).Append(')');
            }

            text.AppendLine();
        }

        text.AppendLine();
        if (findings.Count == 0)
        {
            text.AppendLine(CoreText.T("Nothing was found that needs attention."));
        }
        else
        {
            foreach (var finding in findings)
            {
                text.Append(finding.Level == CheckLevel.Error ? CoreText.T("Problem:") : CoreText.T("Warning:")).Append(' ').AppendLine(finding.Message);
            }
        }

        return text.ToString();
    }
}
