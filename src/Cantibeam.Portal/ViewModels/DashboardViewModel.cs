using Cantibeam.Portal.Infrastructure;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Library;
using Cantibeam.Portal.Services.Organisations;
using Cantibeam.Portal.Services.Planning;
using Cantibeam.Portal.Services.Sync;
using Cantibeam.Sync.Contracts;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.Portal.ViewModels;

/// <summary>The overview: who you are, the next service, drafts due soon, the coming schedules and unread notes.</summary>
public sealed partial class DashboardViewModel(
    CurrentUser user, MemberService members, ScheduleService schedules, NoteService notes, PortalDb portal, LibraryService library, AppLinkService links, RoleService roles, AvailabilityService availability)
    : ViewModelBase(user)
{
    /// <summary>Tasks in coming services that a member said no to, with who that was: they need someone else.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<(TaskView Task, string PersonName)> Declined { get; set; } = [];

    /// <summary>The days on which the user is away.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<AwayView> Away { get; set; } = [];

    /// <summary>Says yes or no to a task of the user.</summary>
    public Task AnswerAsync(Guid roleId, bool accepted) => RunAsync(async id =>
    {
        await roles.AnswerAsync(id, roleId, accepted).ConfigureAwait(false);
        MyTasks = await roles.MyTasksAsync(id, 5).ConfigureAwait(false);
        Declined = await roles.DeclinedAsync(id, 5).ConfigureAwait(false);
    });

    /// <summary>Notes days on which the user is away, both included. True when kept.</summary>
    public Task<bool> AddAwayAsync(DateOnly from, DateOnly to, string? reason) => RunAsync(async id =>
    {
        await availability.AddAsync(id, from, to, reason).ConfigureAwait(false);
        Away = await availability.MineAsync(id).ConfigureAwait(false);
    });

    public Task RemoveAwayAsync(Guid awayId) => RunAsync(async id =>
    {
        await availability.RemoveAsync(id, awayId).ConfigureAwait(false);
        Away = await availability.MineAsync(id).ConfigureAwait(false);
    });

    /// <summary>The user's tasks in coming services.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<TaskView> MyTasks { get; set; } = [];

    /// <summary>One step of getting an organisation started, for its owners.</summary>
    public sealed record SetupStep(string Text, string Href, bool Done);

    /// <summary>The first steps for a new organisation, shown to owners until they are all done; empty otherwise.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<SetupStep> Setup { get; set; } = [];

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
        Setup = Profile.IsOwner ? await SetupAsync(id).ConfigureAwait(false) : [];
        MyTasks = await roles.MyTasksAsync(id, 5).ConfigureAwait(false);
        Declined = await roles.DeclinedAsync(id, 5).ConfigureAwait(false);
        Away = await availability.MineAsync(id).ConfigureAwait(false);
    });

    private async Task<IReadOnlyList<SetupStep>> SetupAsync(Guid id)
    {
        var invited = (await members.ListAsync(id).ConfigureAwait(false)).Count > 1
                      || (await members.ListInvitationsAsync(id).ConfigureAwait(false)).Count > 0;
        var bible = (await library.ListFilesAsync(id, LibraryFileKind.Bible).ConfigureAwait(false)).Count > 0;
        var linked = (await links.ListAsync(id).ConfigureAwait(false)).Any(l => l.Kind == AppLinkKind.Desktop);
        var planned = (await schedules.ListAsync(id, null, null).ConfigureAwait(false)).Count > 0;
        SetupStep[] steps =
        [
            new(PortalText.T("Invite the people who plan the services"), "/organisation#members-heading", invited),
            new(PortalText.T("Add a Bible"), "/library", bible),
            new(PortalText.T("Link the Cantibeam app on the church computer"), "/organisation#apps-heading", linked),
            new(PortalText.T("Plan the first service"), "/schedules?new=true", planned),
        ];
        return steps.All(s => s.Done) ? [] : steps;
    }
}
