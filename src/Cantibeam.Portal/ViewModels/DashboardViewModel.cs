using Cantibeam.Portal.Infrastructure;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Organisations;
using Cantibeam.Portal.Services.Planning;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.Portal.ViewModels;

/// <summary>The overview: who you are, the next service, drafts due soon, the coming schedules and unread notes.</summary>
public sealed partial class DashboardViewModel(CurrentUser user, MemberService members, ScheduleService schedules, NoteService notes, PortalDb portal)
    : ViewModelBase(user)
{
    [ObservableProperty]
    public partial ProfileView? Profile { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<ScheduleListItem> Upcoming { get; set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<NoteView> UnreadNotes { get; set; } = [];

    /// <summary>The first coming schedule, shown large; null when none is planned.</summary>
    [ObservableProperty]
    public partial ScheduleListItem? Next { get; set; }

    /// <summary>Drafts within <see cref="DueDays"/> days, after the next one: they still need work.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<ScheduleListItem> DraftsDue { get; set; } = [];

    /// <summary>How far ahead a draft counts as due.</summary>
    public const int DueDays = 7;

    /// <summary>Today, in the portal's clock.</summary>
    public DateOnly Today => DateOnly.FromDateTime(portal.Now.UtcDateTime);

    public Task InitializeAsync() => RunAsync(async id =>
    {
        Profile = await members.GetProfileAsync(id).ConfigureAwait(false);
        var today = Today;
        var coming = await schedules.ListAsync(id, today, null).ConfigureAwait(false);
        Next = coming.Count > 0 ? coming[0] : null;
        DraftsDue = [.. coming.Skip(1).Where(s => s.Status == Sync.Contracts.ScheduleStatus.Draft && s.Date <= today.AddDays(DueDays))];
        Upcoming = [.. coming.Skip(1).Take(5)];
        UnreadNotes = [.. (await notes.ListAsync(id).ConfigureAwait(false)).Where(n => n.ToMe && !n.IsRead).Take(5)];
    });
}
