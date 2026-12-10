using System.Collections.ObjectModel;
using System.Text;
using Cantibeam.App.Services;
using Cantibeam.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cantibeam.App.ViewModels;

/// <summary>Reports > Song usage: which songs were shown in a period, how often, and a CSV file to report to CCLI.</summary>
public sealed partial class SongUsageViewModel(SongRepository songs, IDialogService dialogs, string licence) : ViewModelBase
{
    public ObservableCollection<SongUsageSummary> Rows { get; } = [];

    /// <summary>First day of the period; by default six months ago, a usual CCLI reporting period.</summary>
    [ObservableProperty]
    public partial DateTime? From { get; set; } = DateTime.Today.AddMonths(-6);

    /// <summary>Last day of the period, included.</summary>
    [ObservableProperty]
    public partial DateTime? To { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial string Total { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExportCommand))]
    public partial bool HasRows { get; private set; }

    /// <summary>Where to report, with the church's licence number, or where to fill it in.</summary>
    public string LicenceText => string.IsNullOrWhiteSpace(licence)
        ? Loc.T("Fill in your church's CCLI licence number in Tools > Options > Text to show it on slides and here.")
        : Loc.F("Report these songs on the CCLI website with licence number {0}.", licence.Trim());

    private (DateTimeOffset From, DateTimeOffset To) Period()
    {
        var from = (From ?? DateTime.Today.AddMonths(-6)).Date;
        var to = (To ?? DateTime.Today).Date;
        if (to < from)
        {
            (from, to) = (to, from);
        }

        return (new DateTimeOffset(from), new DateTimeOffset(to.AddDays(1)));
    }

    partial void OnFromChanged(DateTime? value) => _ = LoadAsync();

    partial void OnToChanged(DateTime? value) => _ = LoadAsync();

    [RelayCommand]
    public async Task LoadAsync()
    {
        var (from, to) = Period();
        var summary = SongUsageReport.Summarise(await songs.GetUsesAsync(from, to));
        Rows.Clear();
        foreach (var row in summary)
        {
            Rows.Add(row);
        }

        HasRows = Rows.Count > 0;
        Total = Loc.F("Songs: {0}, times used: {1}", Rows.Count, Rows.Sum(r => r.Times));
    }

    [RelayCommand(CanExecute = nameof(HasRows))]
    private async Task ExportAsync()
    {
        var (from, to) = Period();
        var name = $"song-usage-{from:yyyy-MM-dd}-{to.AddDays(-1):yyyy-MM-dd}.csv";
        if (await dialogs.SaveFileAsync(Loc.T("Export song usage"), name, new FileFilter(Loc.T("CSV file (Excel)"), "*.csv")) is not { } path)
        {
            return;
        }

        try
        {
            await File.WriteAllTextAsync(path, SongUsageReport.ToCsv([.. Rows]), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await dialogs.ShowMessageAsync(Loc.T("Export song usage"), Loc.F("The file could not be saved: {0}", ex.Message));
        }
    }

    [RelayCommand]
    private async Task ClearAsync()
    {
        if (await dialogs.ConfirmAsync(Loc.T("Clear the song usage log"), Loc.T("Delete the whole song usage log? Export it first if you still need to report it."), Loc.T("Delete")))
        {
            await songs.ClearUsesAsync();
            await LoadAsync();
        }
    }
}
