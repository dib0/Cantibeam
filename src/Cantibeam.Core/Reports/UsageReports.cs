using System.Globalization;
using System.Text;
using Cantibeam.Core.Storage;

namespace Cantibeam.Core.Reports;

/// <summary>The reports in the Reports menu.</summary>
public enum ReportKind
{
    /// <summary>Figures for the period: services, songs used, artists, the most used.</summary>
    Statistics,

    /// <summary>Each song used, how often, first and last.</summary>
    Songs,

    /// <summary>Each artist (author), how many of their songs and how often; "Unknown" when a song has no author.</summary>
    Artists,

    /// <summary>Services and songs per month.</summary>
    Months,

    /// <summary>Songs in the library not used in the period, with when they were last used at all.</summary>
    Unused,
}

/// <summary>A period to report on, counted back from today.</summary>
public enum ReportPeriod
{
    LastMonth,
    Last3Months,
    Last6Months,
    Last12Months,
    ThisYear,
    LastYear,
    Everything,
}

/// <summary>How a column's values are written.</summary>
public enum ReportValue
{
    Text,
    Number,
    Date,
    Month,
}

public sealed record ReportColumn(string Header, double Width, ReportValue Value = ReportValue.Text)
{
    public bool AlignRight => Value == ReportValue.Number;
}

/// <summary>A finished report: a title, the period it covers, columns and rows (strings, numbers or dates).</summary>
public sealed record ReportTable(string Title, string Period, IReadOnlyList<ReportColumn> Columns, IReadOnlyList<object?[]> Rows)
{
    /// <summary>A cell as shown on screen and in PDF: dates and months in this computer's language.</summary>
    public string Display(int row, int column) => Format(Rows[row][column], Columns[column].Value, CultureInfo.CurrentCulture);

    /// <summary>
    /// The report as a CSV file (comma separated, every field quoted, dates as yyyy-MM-dd). Write it as UTF-8 with
    /// a byte order mark so Excel reads the accents.
    /// </summary>
    public string ToCsv()
    {
        var csv = new StringBuilder();
        csv.AppendLine(string.Join(',', Columns.Select(c => Csv.Quote(c.Header))));
        foreach (var row in Rows)
        {
            csv.AppendLine(string.Join(',', row.Select((value, i) => Columns[i].Value == ReportValue.Number && value is int or long or double
                ? Format(value, ReportValue.Number, CultureInfo.InvariantCulture)
                : Csv.Quote(Format(value, Columns[i].Value, CultureInfo.InvariantCulture)))));
        }

        return csv.ToString();
    }

    private static string Format(object? value, ReportValue kind, CultureInfo culture) => value switch
    {
        null => string.Empty,
        DateTime d when kind == ReportValue.Month => ReferenceEquals(culture, CultureInfo.InvariantCulture) ? d.ToString("yyyy-MM", culture) : culture.TextInfo.ToTitleCase(d.ToString("MMMM yyyy", culture)),
        DateTime d => ReferenceEquals(culture, CultureInfo.InvariantCulture) ? d.ToString("yyyy-MM-dd", culture) : d.ToString("d", culture),
        double n => n.ToString("0.#", culture),
        IFormattable f => f.ToString(null, culture),
        _ => value.ToString() ?? string.Empty,
    };
}

/// <summary>Quoting for CSV files that spreadsheet programs open safely.</summary>
public static class Csv
{
    /// <summary>Quotes a field, doubles quotes inside, and keeps spreadsheet programs from running it as a formula.</summary>
    public static string Quote(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        value = value.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t')
        {
            value = "'" + value;
        }

        return "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }
}

/// <summary>Builds the reports from the song usage log and the library.</summary>
public static class UsageReports
{
    /// <summary>The first and last day (both included) of a period, counted back from <paramref name="today"/>.</summary>
    public static (DateTime From, DateTime To) Range(ReportPeriod period, DateTime today)
    {
        today = today.Date;
        return period switch
        {
            ReportPeriod.LastMonth => (today.AddMonths(-1).AddDays(1), today),
            ReportPeriod.Last3Months => (today.AddMonths(-3).AddDays(1), today),
            ReportPeriod.Last6Months => (today.AddMonths(-6).AddDays(1), today),
            ReportPeriod.ThisYear => (new DateTime(today.Year, 1, 1), today),
            ReportPeriod.LastYear => (new DateTime(today.Year - 1, 1, 1), new DateTime(today.Year - 1, 12, 31)),
            ReportPeriod.Everything => (DateTime.MinValue.Date, today),
            _ => (today.AddYears(-1).AddDays(1), today),
        };
    }

    public static string Name(ReportPeriod period) => period switch
    {
        ReportPeriod.LastMonth => CoreText.T("Last month"),
        ReportPeriod.Last3Months => CoreText.T("Last 3 months"),
        ReportPeriod.Last6Months => CoreText.T("Last 6 months"),
        ReportPeriod.ThisYear => CoreText.T("This year"),
        ReportPeriod.LastYear => CoreText.T("Last year"),
        ReportPeriod.Everything => CoreText.T("Everything"),
        _ => CoreText.T("Last 12 months"),
    };

    public static string Name(ReportKind kind) => kind switch
    {
        ReportKind.Songs => CoreText.T("Songs used"),
        ReportKind.Artists => CoreText.T("Artists"),
        ReportKind.Months => CoreText.T("Songs per month"),
        ReportKind.Unused => CoreText.T("Songs not used"),
        _ => CoreText.T("Statistics"),
    };

    /// <summary>The name shown for songs without an author.</summary>
    public static string Unknown => CoreText.T("Unknown");

    /// <summary>
    /// Builds a report. <paramref name="uses"/> are the uses in the period from <paramref name="from"/> to
    /// <paramref name="to"/> (local days, both included), <paramref name="library"/> the songs in the library now,
    /// and <paramref name="lastUses"/> every use logged, for when unused songs were last used.
    /// </summary>
    public static ReportTable Build(ReportKind kind, IReadOnlyList<SongUse> uses, IReadOnlyList<SongSummary> library, IReadOnlyList<SongUse> lastUses, DateTime from, DateTime to)
    {
        ArgumentNullException.ThrowIfNull(uses);
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(lastUses);
        var period = from <= DateTime.MinValue.Date.AddDays(1)
            ? CoreText.F("Up to {0}", to.ToString("d", CultureInfo.CurrentCulture))
            : CoreText.F("{0} to {1}", from.ToString("d", CultureInfo.CurrentCulture), to.ToString("d", CultureInfo.CurrentCulture));
        var title = Name(kind);
        return kind switch
        {
            ReportKind.Songs => new ReportTable(title, period, SongColumns(), SongRows(uses)),
            ReportKind.Artists => new ReportTable(title, period, ArtistColumns(), ArtistRows(uses)),
            ReportKind.Months => new ReportTable(title, period, MonthColumns(), MonthRows(uses)),
            ReportKind.Unused => new ReportTable(title, period, UnusedColumns(), UnusedRows(uses, library, lastUses)),
            _ => new ReportTable(title, period, [new(CoreText.T("Statistic"), 300), new(CoreText.T("Value"), 300)], StatisticRows(uses, library)),
        };
    }

    private static string Artist(string author) => string.IsNullOrWhiteSpace(author) ? Unknown : author.Trim();

    // A song is the same song by its CCLI number, else by its title.
    private static string SongKey(SongUse use) =>
        use.Ccli.Trim().Length > 0 ? "ccli:" + use.Ccli.Trim() : "title:" + use.Title.Trim().ToUpperInvariant();

    private static DateTime Day(SongUse use) => use.UsedAt.LocalDateTime.Date;

    private static ReportColumn[] SongColumns() =>
    [
        new(CoreText.T("Title"), 250), new(CoreText.T("Artist"), 190), new(CoreText.T("CCLI number"), 110),
        new(CoreText.T("Times used"), 100, ReportValue.Number), new(CoreText.T("First used"), 100, ReportValue.Date), new(CoreText.T("Last used"), 100, ReportValue.Date),
    ];

    private static List<object?[]> SongRows(IReadOnlyList<SongUse> uses) =>
    [
        .. SongUsageReport.Summarise(uses).Select(s => new object?[]
        {
            s.Title, Artist(s.Author), s.Ccli, s.Times, s.FirstUsed.LocalDateTime.Date, s.LastUsed.LocalDateTime.Date,
        }),
    ];

    private static ReportColumn[] ArtistColumns() =>
    [
        new(CoreText.T("Artist"), 300), new(CoreText.T("Songs"), 90, ReportValue.Number),
        new(CoreText.T("Times used"), 100, ReportValue.Number), new(CoreText.T("Last used"), 100, ReportValue.Date),
    ];

    private static List<object?[]> ArtistRows(IReadOnlyList<SongUse> uses) =>
    [
        .. uses.GroupBy(u => Artist(u.Author), StringComparer.CurrentCultureIgnoreCase)
            .Select(g => new object?[] { g.Key, g.Select(SongKey).Distinct(StringComparer.Ordinal).Count(), g.Count(), g.Max(Day) })
            .OrderByDescending(r => (int)r[2]!)
            .ThenBy(r => (string)r[0]!, StringComparer.CurrentCultureIgnoreCase),
    ];

    private static ReportColumn[] MonthColumns() =>
    [
        new(CoreText.T("Month"), 180, ReportValue.Month), new(CoreText.T("Services"), 90, ReportValue.Number),
        new(CoreText.T("Times songs were used"), 150, ReportValue.Number), new(CoreText.T("Different songs"), 120, ReportValue.Number),
    ];

    private static List<object?[]> MonthRows(IReadOnlyList<SongUse> uses) =>
    [
        .. uses.GroupBy(u => new DateTime(Day(u).Year, Day(u).Month, 1))
            .OrderBy(g => g.Key)
            .Select(g => new object?[] { g.Key, g.Select(Day).Distinct().Count(), g.Count(), g.Select(SongKey).Distinct(StringComparer.Ordinal).Count() }),
    ];

    private static ReportColumn[] UnusedColumns() =>
    [
        new(CoreText.T("Title"), 300), new(CoreText.T("Artist"), 220), new(CoreText.T("Last used"), 110, ReportValue.Date),
    ];

    private static List<object?[]> UnusedRows(IReadOnlyList<SongUse> uses, IReadOnlyList<SongSummary> library, IReadOnlyList<SongUse> lastUses)
    {
        var usedIds = uses.Where(u => u.SongId is not null).Select(u => u.SongId!.Value).ToHashSet();
        var usedTitles = uses.Select(u => u.Title.Trim()).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        var lastById = lastUses.Where(u => u.SongId is not null).GroupBy(u => u.SongId!.Value).ToDictionary(g => g.Key, g => g.Max(Day));
        var lastByTitle = lastUses.GroupBy(u => u.Title.Trim(), StringComparer.CurrentCultureIgnoreCase).ToDictionary(g => g.Key, g => g.Max(Day), StringComparer.CurrentCultureIgnoreCase);
        return
        [
            .. library.Where(s => !usedIds.Contains(s.Id) && !usedTitles.Contains(s.Title.Trim()))
                .Select(s => new object?[]
                {
                    s.Title, Artist(s.Author),
                    lastById.TryGetValue(s.Id, out var byId) ? byId : lastByTitle.TryGetValue(s.Title.Trim(), out var byTitle) ? byTitle : null,
                })
                .OrderBy(r => r[2] as DateTime? ?? DateTime.MinValue)
                .ThenBy(r => (string)r[0]!, StringComparer.CurrentCultureIgnoreCase),
        ];
    }

    private static List<object?[]> StatisticRows(IReadOnlyList<SongUse> uses, IReadOnlyList<SongSummary> library)
    {
        var services = uses.Select(Day).Distinct().Count();
        var songs = SongUsageReport.Summarise(uses);
        var artists = uses.GroupBy(u => Artist(u.Author), StringComparer.CurrentCultureIgnoreCase).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase).ToList();
        // "Unknown" is no artist to name as the most used.
        var named = artists.FirstOrDefault(g => !string.IsNullOrWhiteSpace(g.First().Author));
        var unused = UnusedRows(uses, library, []).Count;
        var unknown = uses.Count(u => string.IsNullOrWhiteSpace(u.Author));
        List<object?[]> rows =
        [
            [CoreText.T("Services (days with songs)"), services],
            [CoreText.T("Times songs were used"), uses.Count],
            [CoreText.T("Different songs used"), songs.Count],
            [CoreText.T("Different artists"), artists.Count],
            [CoreText.T("Average songs per service"), services == 0 ? 0 : Math.Round((double)uses.Count / services, 1)],
            [CoreText.T("Songs in the library"), library.Count],
            [CoreText.T("Library songs not used in this period"), unused],
            [CoreText.T("Uses of songs without an artist"), unknown],
        ];
        if (songs.Count > 0)
        {
            rows.Add([CoreText.T("Most used song"), CoreText.F("{0} ({1}x)", songs[0].Title, songs[0].Times)]);
            if (named is not null)
            {
                rows.Add([CoreText.T("Most used artist"), CoreText.F("{0} ({1}x)", named.Key, named.Count())]);
            }

            rows.Add([CoreText.T("First service in this period"), uses.Min(Day)]);
            rows.Add([CoreText.T("Last service in this period"), uses.Max(Day)]);
        }

        return rows;
    }
}
