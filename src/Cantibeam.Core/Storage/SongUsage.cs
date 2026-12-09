using System.Globalization;
using System.Text;

namespace Cantibeam.Core.Storage;

/// <summary>One time a song was put on the screen, as it was at that moment (the song may change or be deleted later).</summary>
public sealed record SongUse(long? SongId, string Title, string Author, string Ccli, string Copyright, DateTimeOffset UsedAt);

/// <summary>How often one song was used in a period, for the CCLI report.</summary>
public sealed record SongUsageSummary(string Title, string Author, string Ccli, string Copyright, int Times, DateTimeOffset FirstUsed, DateTimeOffset LastUsed)
{
    /// <summary>When the song was last used, on this computer's clock (the log keeps UTC).</summary>
    public DateTime LastUsedLocal => LastUsed.LocalDateTime;

    /// <summary>One line for screen readers and copying: title, CCLI number, times used and the last date.</summary>
    public override string ToString() =>
        string.Join(", ", new[] { Title, Ccli, $"{Times}×", LastUsedLocal.ToString("d", System.Globalization.CultureInfo.CurrentCulture) }.Where(p => p.Length > 0));
}

/// <summary>Turns the song usage log into a report and a CSV file to report to CCLI.</summary>
public static class SongUsageReport
{
    /// <summary>
    /// A song used again within this time counts once: going live with it, clearing and going live again in the
    /// same service is one use, as CCLI counts it.
    /// </summary>
    public static readonly TimeSpan SameService = TimeSpan.FromHours(6);

    /// <summary>One line per song, most used first. Uses of a song are matched by CCLI number, else by title.</summary>
    public static IReadOnlyList<SongUsageSummary> Summarise(IEnumerable<SongUse> uses)
    {
        ArgumentNullException.ThrowIfNull(uses);
        return [.. uses
            .GroupBy(u => u.Ccli.Trim().Length > 0 ? "ccli:" + u.Ccli.Trim() : "title:" + u.Title.Trim().ToUpperInvariant())
            .Select(g =>
            {
                var latest = g.MaxBy(u => u.UsedAt)!;
                return new SongUsageSummary(latest.Title, latest.Author, latest.Ccli.Trim(), latest.Copyright, g.Count(), g.Min(u => u.UsedAt), latest.UsedAt);
            })
            .OrderByDescending(s => s.Times)
            .ThenBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>A CSV file (comma separated, UTF-8 with a byte order mark so Excel reads the accents) of the summary.</summary>
    public static string ToCsv(IReadOnlyList<SongUsageSummary> summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        var csv = new StringBuilder();
        csv.AppendLine(string.Join(',', new[]
        {
            CoreText.T("Title"), CoreText.T("Author"), CoreText.T("CCLI song number"), CoreText.T("Copyright"), CoreText.T("Times used"), CoreText.T("First used"), CoreText.T("Last used"),
        }.Select(Quote)));
        foreach (var s in summary)
        {
            csv.AppendLine(string.Join(',',
                Quote(s.Title), Quote(s.Author), Quote(s.Ccli), Quote(s.Copyright), s.Times.ToString(CultureInfo.InvariantCulture),
                s.FirstUsed.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), s.LastUsed.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        }

        return csv.ToString();
    }

    // Quotes every field, doubles quotes inside, and keeps spreadsheet programs from running a field as a formula.
    private static string Quote(string value)
    {
        value = value.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@')
        {
            value = "'" + value;
        }

        return "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }
}
