using System.Collections.ObjectModel;
using System.Text;
using Cantibeam.App.Services;
using Cantibeam.Core.Reports;
using Cantibeam.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cantibeam.App.ViewModels;

public sealed record ReportChoice(ReportKind Kind, string Label)
{
    public override string ToString() => Label;
}

/// <summary>A period in the list; null is the one chosen with the dates.</summary>
public sealed record PeriodChoice(ReportPeriod? Period, string Label)
{
    public override string ToString() => Label;
}

public sealed record ReportCell(string Text, double Width, bool AlignRight)
{
    public Avalonia.Media.TextAlignment TextAlignment => AlignRight ? Avalonia.Media.TextAlignment.Right : Avalonia.Media.TextAlignment.Left;
}

/// <summary>A row of a report on screen.</summary>
public sealed record ReportRow(IReadOnlyList<ReportCell> Cells)
{
    /// <summary>The row for screen readers and copying.</summary>
    public override string ToString() => string.Join(", ", Cells.Select(c => c.Text).Where(t => t.Length > 0));
}

/// <summary>The Reports menu's window: a report over a period, on screen and exported as CSV or PDF.</summary>
public sealed partial class ReportsViewModel : ViewModelBase
{
    private readonly SongRepository _songs;
    private readonly IDialogService _dialogs;
    private readonly string _licence;
    private bool _settingPeriod;

    public ReportsViewModel(SongRepository songs, IDialogService dialogs, ReportKind kind, ReportPeriod period, string licence)
    {
        _songs = songs;
        _dialogs = dialogs;
        _licence = licence.Trim();
        Kinds = [.. Enum.GetValues<ReportKind>().Select(k => new ReportChoice(k, UsageReports.Name(k)))];
        Periods = [.. Enum.GetValues<ReportPeriod>().Select(p => new PeriodChoice(p, UsageReports.Name(p))), Custom];
        _settingPeriod = true;
        Kind = Kinds.First(k => k.Kind == kind);
        PeriodChoice = Periods.First(p => p.Period == period);
        (From, To) = Dates(period);
        _settingPeriod = false;
    }

    public static readonly PeriodChoice Custom = new(null, Loc.T("Dates chosen below"));

    public IReadOnlyList<ReportChoice> Kinds { get; }

    public IReadOnlyList<PeriodChoice> Periods { get; }

    // A drop-down whose list goes away (its row or window being taken down) sets null: the choice stays.
    public ReportChoice Kind
    {
        get;
        set
        {
            if (value is not null && SetProperty(ref field, value))
            {
                OnKindChanged(value);
            }
        }
    } = null!;

    public PeriodChoice PeriodChoice
    {
        get;
        set
        {
            if (value is not null && SetProperty(ref field, value))
            {
                OnPeriodChoiceChanged(value);
            }
        }
    } = null!;

    /// <summary>First day of the period; null is from the start of the log.</summary>
    [ObservableProperty] public partial DateTime? From { get; set; }

    /// <summary>Last day of the period, included.</summary>
    [ObservableProperty] public partial DateTime? To { get; set; }

    public ObservableCollection<ReportRow> Rows { get; } = [];

    [ObservableProperty] public partial IReadOnlyList<ReportCell> Header { get; private set; } = [];

    /// <summary>The report as last made, for exporting.</summary>
    [ObservableProperty] public partial ReportTable? Table { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExportCsvCommand), nameof(ExportPdfCommand))]
    public partial bool HasRows { get; private set; }

    /// <summary>How many rows, or what was saved.</summary>
    [ObservableProperty] public partial string Status { get; private set; } = string.Empty;

    private static (DateTime? From, DateTime To) Dates(ReportPeriod period)
    {
        var (from, to) = UsageReports.Range(period, DateTime.Today);
        return (period == ReportPeriod.Everything ? null : from, to);
    }

    private void OnKindChanged(ReportChoice value) => Reload();

    private void OnPeriodChoiceChanged(PeriodChoice value)
    {
        if (_settingPeriod || value.Period is not { } period)
        {
            return;
        }

        _settingPeriod = true;
        (From, To) = Dates(period);
        _settingPeriod = false;
        Reload();
    }

    // Dates changed by hand make it a period of its own.
    partial void OnFromChanged(DateTime? value) => OnDatesChanged();

    partial void OnToChanged(DateTime? value) => OnDatesChanged();

    private void OnDatesChanged()
    {
        if (_settingPeriod)
        {
            return;
        }

        _settingPeriod = true;
        PeriodChoice = Custom;
        _settingPeriod = false;
        Reload();
    }

    private void Reload() => _ = _settingPeriod ? Task.CompletedTask : LoadAsync();

    private (DateTime? From, DateTime To) Period()
    {
        var from = From?.Date;
        var to = (To ?? DateTime.Today).Date;
        if (from > to)
        {
            (from, to) = (to, from.Value);
        }

        return (from, to);
    }

    // Each change starts a load; only the latest one is shown, whichever finishes last.
    private int _loads;

    [RelayCommand]
    public async Task LoadAsync()
    {
        var load = ++_loads;
        var (from, to) = Period();
        var start = from is { } f ? new DateTimeOffset(f) : DateTimeOffset.MinValue;
        var uses = await _songs.GetUsesAsync(start, new DateTimeOffset(to.AddDays(1)));
        var kind = Kind.Kind;
        IReadOnlyList<Core.Storage.SongSummary> library = kind is ReportKind.Statistics or ReportKind.Unused ? await _songs.GetAllSummariesAsync() : [];
        IReadOnlyList<SongUse> all = kind == ReportKind.Unused ? await _songs.GetUsesAsync(DateTimeOffset.MinValue, DateTimeOffset.MaxValue) : [];
        var table = UsageReports.Build(kind, uses, library, all, from ?? DateTime.MinValue.Date, to);
        if (load != _loads)
        {
            return; // Another report or period was chosen meanwhile; its own load shows it.
        }

        Table = table;
        Header = [.. table.Columns.Select(c => new ReportCell(c.Header, c.Width, c.AlignRight))];
        Rows.Clear();
        for (var r = 0; r < table.Rows.Count; r++)
        {
            Rows.Add(new ReportRow([.. table.Columns.Select((c, i) => new ReportCell(table.Display(r, i), c.Width, c.AlignRight))]));
        }

        HasRows = Rows.Count > 0;
        Status = Rows.Count == 1 ? Loc.T("1 row") : Loc.F("{0} rows", Rows.Count);
    }

    private string FileName(string extension)
    {
        var (from, to) = Period();
        return $"cantibeam-{Kind.Kind.ToString().ToLowerInvariant()}-{(from is { } f ? f.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + "-" : string.Empty)}{to.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}{extension}";
    }

    [RelayCommand(CanExecute = nameof(HasRows))]
    private async Task ExportCsvAsync()
    {
        if (Table is not { } table
            || await _dialogs.SaveFileAsync(Loc.T("Export report"), FileName(".csv"), new FileFilter(Loc.T("CSV file (Excel)"), "*.csv")) is not { } path)
        {
            return;
        }

        await SaveAsync(path, () => File.WriteAllTextAsync(path, table.ToCsv(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)));
    }

    [RelayCommand(CanExecute = nameof(HasRows))]
    private async Task ExportPdfAsync()
    {
        if (Table is not { } table
            || await _dialogs.SaveFileAsync(Loc.T("Export report"), FileName(".pdf"), new FileFilter(Loc.T("PDF file"), "*.pdf")) is not { } path)
        {
            return;
        }

        var subtitle = _licence.Length == 0 ? null : Loc.F("CCLI licence {0}", _licence);
        await SaveAsync(path, () => Task.Run(() => ReportPdf.Save(table, path, subtitle)));
    }

    private async Task SaveAsync(string path, Func<Task> save)
    {
        try
        {
            await save();
            Status = Loc.F("Saved as {0}", Path.GetFileName(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await _dialogs.ShowMessageAsync(Loc.T("Export report"), Loc.F("The file could not be saved: {0}", ex.Message));
        }
    }
}
