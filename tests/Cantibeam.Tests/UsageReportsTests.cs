using System.Globalization;
using Cantibeam.Core.Reports;
using Cantibeam.Core.Storage;

namespace Cantibeam.Tests;

public sealed class UsageReportsTests
{
    private static SongUse Use(string title, string author, DateTime day, long? id = null, string ccli = "") =>
        new(id, title, author, ccli, string.Empty, new DateTimeOffset(day.AddHours(10)));

    private static readonly DateTime Sunday1 = new(2026, 11, 1);
    private static readonly DateTime Sunday2 = new(2026, 11, 8);
    private static readonly DateTime Sunday3 = new(2026, 12, 6);

    private static readonly SongUse[] Uses =
    [
        Use("Amazing Grace", "John Newton", Sunday1, 1, "22025"),
        Use("Be Thou My Vision", "", Sunday1, 2),
        Use("Amazing Grace", "John Newton", Sunday2, 1, "22025"),
        Use("How Great Thou Art", "Carl Boberg", Sunday2, 3),
        Use("Amazing Grace", "John Newton", Sunday3, 1, "22025"),
        Use("Be Thou My Vision", "  ", Sunday3, 2),
    ];

    private static readonly SongSummary[] Library =
    [
        new(1, "Amazing Grace", "John Newton"), new(2, "Be Thou My Vision", ""), new(3, "How Great Thou Art", "Carl Boberg"),
        new(4, "Old Hymn", "Isaac Watts"), new(5, "Never Sung", ""),
    ];

    private static ReportTable Build(ReportKind kind, IReadOnlyList<SongUse>? uses = null, IReadOnlyList<SongUse>? all = null) =>
        UsageReports.Build(kind, uses ?? Uses, Library, all ?? [], new DateTime(2026, 11, 1), new DateTime(2026, 12, 10));

    [Fact]
    public void Songs_are_counted_with_their_artist_or_unknown()
    {
        var table = Build(ReportKind.Songs);
        Assert.Equal("Songs used", table.Title);
        Assert.Equal(["Title", "Artist", "CCLI number", "Times used", "First used", "Last used"], table.Columns.Select(c => c.Header));
        Assert.Equal(["Amazing Grace", "Be Thou My Vision", "How Great Thou Art"], table.Rows.Select(r => (string)r[0]!));
        Assert.Equal(3, table.Rows[0][3]);
        Assert.Equal(Sunday1, table.Rows[0][4]);
        Assert.Equal(Sunday3, table.Rows[0][5]);
        Assert.Equal("Unknown", table.Rows[1][1]);
        Assert.True(table.Columns[3].AlignRight);
        Assert.False(table.Columns[0].AlignRight);
    }

    [Fact]
    public void Artists_are_counted_most_used_first_with_unknown_for_no_author()
    {
        var table = Build(ReportKind.Artists);
        Assert.Equal(["Artist", "Songs", "Times used", "Last used"], table.Columns.Select(c => c.Header));
        Assert.Equal(["John Newton", "Unknown", "Carl Boberg"], table.Rows.Select(r => (string)r[0]!));
        Assert.Equal(new object?[] { "John Newton", 1, 3, Sunday3 }, table.Rows[0]);
        Assert.Equal(new object?[] { "Unknown", 1, 2, Sunday3 }, table.Rows[1]);
    }

    [Fact]
    public void Months_count_services_uses_and_different_songs()
    {
        var table = Build(ReportKind.Months);
        Assert.Equal(2, table.Rows.Count);
        Assert.Equal(new object?[] { new DateTime(2026, 11, 1), 2, 4, 3 }, table.Rows[0]);
        Assert.Equal(new object?[] { new DateTime(2026, 12, 1), 1, 2, 2 }, table.Rows[1]);
        using (new CultureScope("en-GB"))
        {
            Assert.Equal("November 2026", table.Display(0, 0));
        }

        Assert.StartsWith("\"2026-11\",2,4,3", table.ToCsv().Split('\n')[1], StringComparison.Ordinal);
    }

    [Fact]
    public void Unused_songs_show_when_they_were_last_used_at_all()
    {
        var all = Uses.Append(Use("Old Hymn", "Isaac Watts", new DateTime(2024, 5, 5), 4)).ToArray();
        var table = Build(ReportKind.Unused, all: all);
        Assert.Equal(["Title", "Artist", "Last used"], table.Columns.Select(c => c.Header));
        Assert.Equal(new object?[] { "Never Sung", "Unknown", null }, table.Rows[0]);
        Assert.Equal(new object?[] { "Old Hymn", "Isaac Watts", new DateTime(2024, 5, 5) }, table.Rows[1]);
        Assert.Equal(string.Empty, table.Display(0, 2));
    }

    [Fact]
    public void Statistics_sum_up_the_period()
    {
        var table = Build(ReportKind.Statistics);
        var values = table.Rows.ToDictionary(r => (string)r[0]!, r => r[1]);
        Assert.Equal(3, values["Services (days with songs)"]);
        Assert.Equal(6, values["Times songs were used"]);
        Assert.Equal(3, values["Different songs used"]);
        Assert.Equal(3, values["Different artists"]);
        Assert.Equal(2.0, values["Average songs per service"]);
        Assert.Equal(5, values["Songs in the library"]);
        Assert.Equal(2, values["Library songs not used in this period"]);
        Assert.Equal(2, values["Uses of songs without an artist"]);
        Assert.Equal("Amazing Grace (3x)", values["Most used song"]);
        Assert.Equal("John Newton (3x)", values["Most used artist"]);

        // Songs without an author are never named as the most used artist.
        var anonymous = Build(ReportKind.Statistics, uses: [Use("A", "", Sunday1), Use("B", "", Sunday1), Use("C", "Someone", Sunday2)]);
        Assert.Equal("Someone (1x)", anonymous.Rows.Single(r => (string)r[0]! == "Most used artist")[1]);
        Assert.DoesNotContain(Build(ReportKind.Statistics, uses: [Use("A", "", Sunday1)]).Rows, r => (string)r[0]! == "Most used artist");
        Assert.Equal(Sunday1, values["First service in this period"]);
        Assert.Equal(Sunday3, values["Last service in this period"]);

        // An empty period has no "most used" lines and no division by zero.
        var empty = Build(ReportKind.Statistics, uses: []);
        Assert.Equal(0.0, empty.Rows.Single(r => (string)r[0]! == "Average songs per service")[1]);
        Assert.DoesNotContain(empty.Rows, r => (string)r[0]! == "Most used song");
    }

    [Fact]
    public void Csv_quotes_text_and_keeps_formulas_out()
    {
        var uses = new[] { Use("=HYPERLINK(\"x\")", "Smith, \"Jr\"", Sunday1) };
        var csv = Build(ReportKind.Songs, uses).ToCsv();
        var lines = csv.Split(Environment.NewLine);
        Assert.Equal("\"Title\",\"Artist\",\"CCLI number\",\"Times used\",\"First used\",\"Last used\"", lines[0]);
        Assert.Equal("\"'=HYPERLINK(\"\"x\"\")\",\"Smith, \"\"Jr\"\"\",\"\",1,\"2026-11-01\",\"2026-11-01\"", lines[1]);
        Assert.Equal("\"'-1\"", Csv.Quote("-1"));
        Assert.Equal("\"'\t=1+1\"", Csv.Quote("\t=1+1"));
        Assert.Equal("\"a b\"", Csv.Quote("a\r\nb").Replace("  ", " ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(ReportPeriod.LastMonth, "2026-11-11", "2026-12-10")]
    [InlineData(ReportPeriod.Last3Months, "2026-09-11", "2026-12-10")]
    [InlineData(ReportPeriod.Last6Months, "2026-06-11", "2026-12-10")]
    [InlineData(ReportPeriod.Last12Months, "2025-12-11", "2026-12-10")]
    [InlineData(ReportPeriod.ThisYear, "2026-01-01", "2026-12-10")]
    [InlineData(ReportPeriod.LastYear, "2025-01-01", "2025-12-31")]
    [InlineData(ReportPeriod.Everything, "0001-01-01", "2026-12-10")]
    public void Periods_count_back_from_today(ReportPeriod period, string from, string to)
    {
        var (start, end) = UsageReports.Range(period, new DateTime(2026, 12, 10, 15, 0, 0));
        Assert.Equal(from, start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Assert.Equal(to, end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Assert.False(string.IsNullOrEmpty(UsageReports.Name(period)));
    }

    [Fact]
    public void The_period_is_described()
    {
        using var culture = new CultureScope("en-GB");
        Assert.Equal("01/11/2026 to 10/12/2026", Build(ReportKind.Songs).Period);
        Assert.Equal("Up to 10/12/2026", UsageReports.Build(ReportKind.Songs, [], [], [], DateTime.MinValue, new DateTime(2026, 12, 10)).Period);
        Assert.All(Enum.GetValues<ReportKind>(), k => Assert.False(string.IsNullOrEmpty(UsageReports.Name(k))));
    }

    private sealed class CultureScope : IDisposable
    {
        private readonly CultureInfo _old = CultureInfo.CurrentCulture;

        public CultureScope(string name) => CultureInfo.CurrentCulture = new CultureInfo(name);

        public void Dispose() => CultureInfo.CurrentCulture = _old;
    }
}
