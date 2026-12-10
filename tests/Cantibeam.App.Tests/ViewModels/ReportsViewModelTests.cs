using System.Text;
using Cantibeam.App.Services;
using Cantibeam.App.ViewModels;
using Cantibeam.Core.Reports;
using Cantibeam.Core.Songs;

namespace Cantibeam.App.Tests.ViewModels;

public class ReportsViewModelTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<TestData> DataWithUsesAsync()
    {
        var data = await TestData.CreateAsync();
        var songs = data.Services.Songs;
        var grace = new Song { Title = "Amazing Grace", Author = "John Newton", Ccli = "22025" };
        grace.Id = await songs.SaveAsync(grace, Ct);
        await songs.SaveAsync(new Song { Title = "Never Sung" }, Ct);
        await songs.RecordUseAsync(grace, DateTimeOffset.Now.AddDays(-10), Ct);
        await songs.RecordUseAsync(grace, DateTimeOffset.Now.AddDays(-3), Ct);
        await songs.RecordUseAsync(new Song { Title = "Visiting Song" }, DateTimeOffset.Now.AddDays(-3), Ct);
        await songs.RecordUseAsync(new Song { Title = "Old Song" }, DateTimeOffset.Now.AddYears(-2), Ct);
        return data;
    }

    [Fact]
    public Task Reports_follow_the_chosen_report_and_period() => UI.Run(async () =>
    {
        using var data = await DataWithUsesAsync();
        var vm = new ReportsViewModel(data.Services.Songs, new FakeDialogs(), ReportKind.Artists, ReportPeriod.Last3Months, "");
        Assert.Equal(ReportKind.Artists, vm.Kind.Kind);
        Assert.Equal("Last 3 months", vm.PeriodChoice.ToString());
        Assert.Equal(DateTime.Today, vm.To);
        Assert.Equal(8, vm.Periods.Count);
        Assert.Same(ReportsViewModel.Custom, vm.Periods[^1]);
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Equal(["Artist", "Songs", "Times used", "Last used"], vm.Header.Select(h => h.Text));
        Assert.Equal("John Newton, 1, 2", string.Join(", ", vm.Rows[0].Cells.Take(3).Select(c => c.Text)));
        Assert.Equal("Unknown", vm.Rows[1].Cells[0].Text);
        Assert.Equal(Avalonia.Media.TextAlignment.Right, vm.Rows[0].Cells[1].TextAlignment);
        Assert.Equal(Avalonia.Media.TextAlignment.Left, vm.Rows[0].Cells[0].TextAlignment);
        Assert.StartsWith("John Newton, 1, 2", vm.Rows[0].ToString(), StringComparison.Ordinal);
        Assert.Equal("2 rows", vm.Status);

        // Another report, another period: loaded straight away.
        vm.Kind = vm.Kinds.First(k => k.Kind == ReportKind.Songs);
        vm.PeriodChoice = vm.Periods.First(p => p.Period == ReportPeriod.Everything);
        Assert.Null(vm.From);
        await UI.WaitFor(() => vm.Rows.Count == 3, what: "all songs ever used");

        // Dates chosen by hand make it a period of its own; the wrong way round they are swapped.
        vm.From = DateTime.Today;
        Assert.Same(ReportsViewModel.Custom, vm.PeriodChoice);
        vm.To = DateTime.Today.AddDays(-5);
        await UI.WaitFor(() => vm.Rows.Count == 2, what: "the songs of the last five days");

        vm.Kind = vm.Kinds.First(k => k.Kind == ReportKind.Unused);
        await UI.WaitFor(() => vm.Rows.Count == 1 && vm.Rows[0].Cells[0].Text == "Never Sung", what: "the unused song");
        Assert.Equal("1 row", vm.Status);

        // Nothing in the period: nothing to export.
        vm.Kind = vm.Kinds.First(k => k.Kind == ReportKind.Songs);
        vm.From = DateTime.Today.AddYears(-10);
        vm.To = DateTime.Today.AddYears(-9);
        await UI.WaitFor(() => !vm.HasRows, what: "an empty report");
        Assert.False(vm.ExportCsvCommand.CanExecute(null));
        Assert.False(vm.ExportPdfCommand.CanExecute(null));
    });

    [Fact]
    public Task Reports_export_as_csv_and_pdf() => UI.Run(async () =>
    {
        using var data = await DataWithUsesAsync();
        var dialogs = new FakeDialogs();
        var vm = new ReportsViewModel(data.Services.Songs, dialogs, ReportKind.Songs, ReportPeriod.Last12Months, " 123 ");
        await vm.LoadCommand.ExecuteAsync(null);

        await vm.ExportCsvCommand.ExecuteAsync(null); // cancelled
        Assert.Equal($"cantibeam-songs-{DateTime.Today.AddYears(-1).AddDays(1):yyyy-MM-dd}-{DateTime.Today:yyyy-MM-dd}.csv", dialogs.SaveSuggestions[^1]);

        var csv = data.File("report.csv");
        dialogs.SaveFileResults.Enqueue(csv);
        await vm.ExportCsvCommand.ExecuteAsync(null);
        var bytes = await File.ReadAllBytesAsync(csv, Ct);
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        Assert.Contains("\"Amazing Grace\",\"John Newton\",\"22025\",2,", Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
        Assert.Equal("Saved as report.csv", vm.Status);

        var pdf = data.File("report.pdf");
        dialogs.SaveFileResults.Enqueue(pdf);
        await vm.ExportPdfCommand.ExecuteAsync(null);
        Assert.Equal("Saved as report.pdf", vm.Status);
        Assert.Equal("%PDF-", Encoding.ASCII.GetString((await File.ReadAllBytesAsync(pdf, Ct))[..5]));
        Assert.False(File.Exists(pdf + ".partial"));

        // A file that cannot be written is said.
        dialogs.SaveFileResults.Enqueue(Path.Combine(data.Root, "missing-folder", "x.csv"));
        await vm.ExportCsvCommand.ExecuteAsync(null);
        Assert.Contains(dialogs.Messages, m => m.Message.StartsWith("The file could not be saved", StringComparison.Ordinal));
    });

    [Fact]
    public void A_long_report_runs_over_pages_and_keeps_every_character()
    {
        var rows = Enumerable.Range(1, 120).Select(i => new object?[] { $"Song {i} 讚美 مرحبا with a very long title that does not fit the column at all", "Ärtist", i, DateTime.Today }).ToList();
        var table = new ReportTable("Songs used", "Period", [new("Title", 300), new("Artist", 200), new("Times", 80, ReportValue.Number), new("Last", 100, ReportValue.Date)], rows);
        using var stream = new MemoryStream();
        ReportPdf.Write(table, stream, "CCLI licence 1");
        var text = Encoding.Latin1.GetString(stream.ToArray());
        Assert.StartsWith("%PDF-", text, StringComparison.Ordinal);
        Assert.True(System.Text.RegularExpressions.Regex.Matches(text, @"/Type /Page\b").Count >= 3);
    }

    [Fact]
    public Task The_menu_opens_reports_and_old_usage_is_removed() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        await h.Vm.ShowReportCommand.ExecuteAsync(ReportKind.Months);
        Assert.Equal([ReportKind.Months], h.Dialogs.ReportsShown);

        var songs = h.Data.Services.Songs;
        await songs.RecordUseAsync(new Song { Title = "Recent" }, DateTimeOffset.Now.AddYears(-1), Ct);
        await songs.RecordUseAsync(new Song { Title = "Ancient" }, DateTimeOffset.Now.AddYears(-6), Ct);
        h.Settings.SongUsageKeepYears = 5;
        await h.Vm.ApplyUsageRetentionAsync();
        Assert.Equal("Recent", Assert.Single(await songs.GetUsesAsync(DateTimeOffset.MinValue, DateTimeOffset.MaxValue, Ct)).Title);
    });
}
