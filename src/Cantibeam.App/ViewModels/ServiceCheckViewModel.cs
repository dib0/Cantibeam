using System.Collections.ObjectModel;
using Cantibeam.App.Services;
using Cantibeam.Core.Schedules;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cantibeam.App.ViewModels;

/// <summary>The pre-service check window: what was found, a summary, and checking again after fixing things.</summary>
public sealed partial class ServiceCheckViewModel(Func<Task<IReadOnlyList<CheckFinding>>> check) : ViewModelBase
{
    public ObservableCollection<CheckFinding> Findings { get; } = [];

    [ObservableProperty]
    public partial string Summary { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsReady { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(GoToItemCommand))]
    public partial CheckFinding? Selected { get; set; }

    /// <summary>The schedule item to select after the window closes, when the user asked to go to one.</summary>
    public ScheduleItem? Chosen { get; private set; }

    /// <summary>Raised when the window should close.</summary>
    public event EventHandler? CloseRequested;

    [RelayCommand]
    public async Task CheckAsync()
    {
        var findings = await check();
        Findings.Clear();
        foreach (var finding in findings)
        {
            Findings.Add(finding);
        }

        Summary = Describe(findings);
        IsReady = findings.Count == 0;
    }

    /// <summary>"Ready for the service", or how many problems and warnings were found.</summary>
    public static string Describe(IReadOnlyList<CheckFinding> findings)
    {
        var errors = findings.Count(f => f.Level == CheckLevel.Error);
        var warnings = findings.Count - errors;
        return (errors, warnings) switch
        {
            (0, 0) => Loc.T("Ready for the service: nothing was found that needs attention."),
            (0, _) => Loc.F("No problems. Warnings: {0}.", warnings),
            _ => Loc.F("Problems: {0}, warnings: {1}. Look at them before the service.", errors, warnings),
        };
    }

    private bool CanGoToItem() => Selected?.Item is not null;

    [RelayCommand(CanExecute = nameof(CanGoToItem))]
    private void GoToItem()
    {
        Chosen = Selected?.Item;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }
}
