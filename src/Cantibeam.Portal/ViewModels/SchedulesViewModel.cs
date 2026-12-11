using Cantibeam.Portal.Infrastructure;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Planning;
using Cantibeam.Sync.Contracts;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.Portal.ViewModels;

/// <summary>The list of schedules, coming ones first or all, and making a new one.</summary>
public sealed partial class SchedulesViewModel(CurrentUser user, ScheduleService schedules, PortalDb portal) : ViewModelBase(user)
{
    [ObservableProperty]
    public partial IReadOnlyList<ScheduleListItem> Schedules { get; set; } = [];

    /// <summary>Show past schedules too.</summary>
    [ObservableProperty]
    public partial bool ShowPast { get; set; }

    /// <summary>The date for a new schedule; the coming Sunday by default.</summary>
    [ObservableProperty]
    public partial DateOnly NewDate { get; set; }

    [ObservableProperty]
    public partial string NewTitle { get; set; } = string.Empty;

    /// <summary>The id of the schedule just made, so the page can open it.</summary>
    public Guid? Created { get; private set; }

    public Task InitializeAsync()
    {
        var today = Today;
        NewDate = today.AddDays(((int)DayOfWeek.Sunday - (int)today.DayOfWeek + 7) % 7);
        return LoadAsync();
    }

    public Task LoadAsync() => RunAsync(async id => Schedules = await schedules.ListAsync(id, ShowPast ? null : Today, null).ConfigureAwait(false));

    public async Task<bool> CreateAsync()
    {
        Created = null;
        var ok = await RunAsync(async id => Created = await schedules.CreateAsync(id, NewDate, NewTitle, ScheduleStatus.Draft).ConfigureAwait(false)).ConfigureAwait(false);
        if (ok)
        {
            NewTitle = string.Empty;
        }

        return ok;
    }

    public async Task DeleteAsync(Guid scheduleId)
    {
        if (await RunAsync(id => schedules.DeleteAsync(id, scheduleId), "The schedule was deleted.").ConfigureAwait(false))
        {
            Schedules = [.. Schedules.Where(s => s.Id != scheduleId)];
        }
    }

    private DateOnly Today => DateOnly.FromDateTime(portal.Now.UtcDateTime);
}
