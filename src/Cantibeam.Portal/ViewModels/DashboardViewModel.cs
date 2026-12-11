using Cantibeam.Portal.Infrastructure;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Organisations;
using Cantibeam.Portal.Services.Planning;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.Portal.ViewModels;

/// <summary>The overview: who you are, the coming schedules and unread notes.</summary>
public sealed partial class DashboardViewModel(CurrentUser user, MemberService members, ScheduleService schedules, NoteService notes, PortalDb portal)
    : ViewModelBase(user)
{
    [ObservableProperty]
    public partial ProfileView? Profile { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<ScheduleListItem> Upcoming { get; set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<NoteView> UnreadNotes { get; set; } = [];

    public Task InitializeAsync() => RunAsync(async id =>
    {
        Profile = await members.GetProfileAsync(id).ConfigureAwait(false);
        var today = DateOnly.FromDateTime(portal.Now.UtcDateTime);
        Upcoming = [.. (await schedules.ListAsync(id, today, null).ConfigureAwait(false)).Take(5)];
        UnreadNotes = [.. (await notes.ListAsync(id).ConfigureAwait(false)).Where(n => n.ToMe && !n.IsRead).Take(5)];
    });
}
