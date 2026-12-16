using System.Collections.ObjectModel;
using Cantibeam.App.Services;
using Cantibeam.Import.Songs;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cantibeam.App.ViewModels;

/// <summary>The plan the user chose, with the token to read it.</summary>
public sealed record PlanChoice(string ApplicationId, string Secret, PlanSummary Plan);

/// <summary>
/// File > New schedule from Planning Center, or Send schedule to Planning Center: sign in with a personal access
/// token and pick an upcoming plan.
/// </summary>
public sealed partial class PlanPickerViewModel(PlanningCenterPlans client, string applicationId, bool sending = false) : ViewModelBase
{
    /// <summary>True when the schedule is sent to the plan, false when a schedule is made from it.</summary>
    public bool IsSending => sending;

    public string WindowTitle => sending ? Loc.T("Send schedule to Planning Center") : Loc.T("New schedule from Planning Center");

    public string OkText => sending ? Loc.T("Send to this plan") : Loc.T("Make schedule");

    public ObservableCollection<PlanSummary> Plans { get; } = [];

    public string TokenHelp => Loc.F("Sign in with a personal access token: make one at {0} and enter its application ID and secret. The secret is used now only and not saved.", Import.Songs.Formats.PlanningCenterFormat.TokenPage);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FindPlansCommand))]
    public partial string ApplicationId { get; set; } = applicationId;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FindPlansCommand))]
    public partial string Secret { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChoose))]
    public partial PlanSummary? SelectedPlan { get; set; }

    [ObservableProperty]
    public partial string Status { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FindPlansCommand))]
    public partial bool IsBusy { get; private set; }

    public bool CanChoose => SelectedPlan is not null;

    /// <summary>The choice to return when OK is pressed.</summary>
    public PlanChoice? Choice => SelectedPlan is { } plan ? new PlanChoice(ApplicationId.Trim(), Secret.Trim(), plan) : null;

    private bool CanFind() => !IsBusy && !string.IsNullOrWhiteSpace(ApplicationId) && !string.IsNullOrWhiteSpace(Secret);

    [RelayCommand(CanExecute = nameof(CanFind))]
    private async Task FindPlansAsync()
    {
        IsBusy = true;
        Status = Loc.T("Looking for plans...");
        Plans.Clear();
        try
        {
            foreach (var plan in await client.GetUpcomingAsync(ApplicationId, Secret))
            {
                Plans.Add(plan);
            }

            SelectedPlan = Plans.FirstOrDefault();
            Status = Plans.Count == 0 ? Loc.T("No upcoming plans were found.") : Loc.F("Upcoming plans: {0}", Plans.Count);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Status = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
