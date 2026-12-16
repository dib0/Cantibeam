using Cantibeam.Core.Schedules;
using Cantibeam.Portal.Infrastructure;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Planning;
using Cantibeam.Sync.Contracts;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.Portal.ViewModels;

/// <summary>The list of schedules, coming ones first or all, and making a new one.</summary>
public sealed partial class SchedulesViewModel(CurrentUser user, ScheduleService schedules, PortalDb portal, SharingService sharing) : ViewModelBase(user)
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

    /// <summary>What a new schedule starts with: empty, "standard" (the standard liturgy), "template:{id}" or "copy:{id}" (an earlier schedule).</summary>
    [ObservableProperty]
    public partial string StartWith { get; set; } = string.Empty;

    /// <summary>The organisation's templates, to start a schedule from.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<TemplateListItem> Templates { get; set; } = [];

    /// <summary>The latest schedules, newest first, to copy from.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<ScheduleListItem> Earlier { get; set; } = [];

    /// <summary>The path of the organisation's calendar feed, or null when an owner did not turn it on.</summary>
    [ObservableProperty]
    public partial string? CalendarLink { get; set; }

    /// <summary>How many schedules <see cref="Earlier"/> offers.</summary>
    public const int EarlierCount = 12;

    /// <summary>The id of the schedule just made, so the page can open it.</summary>
    public Guid? Created { get; private set; }

    public Task InitializeAsync()
    {
        var today = Today;
        NewDate = today.AddDays(((int)DayOfWeek.Sunday - (int)today.DayOfWeek + 7) % 7);
        return LoadAsync();
    }

    /// <summary>Deleted schedules that can still be restored.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<DeletedSchedule> Deleted { get; set; } = [];

    public Task LoadAsync() => RunAsync(async id =>
    {
        Schedules = await schedules.ListAsync(id, ShowPast ? null : Today, null).ConfigureAwait(false);
        Deleted = await schedules.ListDeletedAsync(id).ConfigureAwait(false);
        Templates = await schedules.ListTemplatesAsync(id).ConfigureAwait(false);
        CalendarLink = await sharing.CalendarLinkAsync(id).ConfigureAwait(false);
        var today = Today;
        Earlier = [.. (await schedules.ListAsync(id, today.AddYears(-1), today.AddDays(60)).ConfigureAwait(false))
            .OrderByDescending(s => s.Date).Take(EarlierCount)];
    });

    public async Task<bool> CreateAsync()
    {
        Created = null;
        var (kind, source) = Source(StartWith);
        // Without a title of its own, the new schedule takes the title of what it starts from.
        var title = !string.IsNullOrWhiteSpace(NewTitle) ? NewTitle
            : kind == "template" ? Templates.FirstOrDefault(t => t.Id == source)?.Name ?? NewTitle
            : kind == "copy" ? Earlier.FirstOrDefault(s => s.Id == source)?.Title ?? NewTitle
            : StartWith == Standard ? PortalText.T("Standard liturgy")
            : NewTitle;
        var ok = await RunAsync(async id => Created = kind switch
        {
            _ when StartWith == Standard => await schedules.CreateWithItemsAsync(id, NewDate, title, ScheduleTemplates.StandardLiturgy(PortalText.T).Items).ConfigureAwait(false),
            "template" => await schedules.CreateFromTemplateAsync(id, source, NewDate, title).ConfigureAwait(false),
            "copy" => await schedules.CopyAsync(id, source, NewDate, title).ConfigureAwait(false),
            _ => await schedules.CreateAsync(id, NewDate, title, ScheduleStatus.Draft).ConfigureAwait(false),
        }).ConfigureAwait(false);
        if (ok)
        {
            NewTitle = StartWith = string.Empty;
        }

        return ok;
    }

    public async Task DeleteAsync(Guid scheduleId)
    {
        if (await RunAsync(async id =>
            {
                await schedules.DeleteAsync(id, scheduleId).ConfigureAwait(false);
                Deleted = await schedules.ListDeletedAsync(id).ConfigureAwait(false);
            }, "The schedule was moved to Recently deleted.").ConfigureAwait(false))
        {
            Schedules = [.. Schedules.Where(s => s.Id != scheduleId)];
        }
    }

    /// <summary>Takes a schedule out of the trash and shows it in the list again.</summary>
    public async Task RestoreAsync(Guid scheduleId)
    {
        var title = Deleted.FirstOrDefault(d => d.Id == scheduleId)?.Title;
        if (await RunAsync(id => schedules.RestoreAsync(id, scheduleId)).ConfigureAwait(false))
        {
            await LoadAsync().ConfigureAwait(false);
            Status = PortalText.F("{0} is back.", title ?? string.Empty);
        }
    }

    /// <summary>The <see cref="StartWith"/> value of the standard liturgy.</summary>
    public const string Standard = "standard";

    private static (string Kind, Guid Id) Source(string? value) =>
        value?.Split(':') is [var kind, var id] && Guid.TryParse(id, out var guid) ? (kind, guid) : (string.Empty, Guid.Empty);

    /// <summary>Deletes a template; schedules made from it keep their items.</summary>
    public async Task DeleteTemplateAsync(Guid templateId)
    {
        var name = Templates.FirstOrDefault(t => t.Id == templateId)?.Name ?? string.Empty;
        if (await RunAsync(id => schedules.DeleteTemplateAsync(id, templateId)).ConfigureAwait(false))
        {
            Templates = [.. Templates.Where(t => t.Id != templateId)];
            if (StartWith == "template:" + templateId)
            {
                StartWith = string.Empty;
            }

            Status = PortalText.F("The template {0} was deleted.", name);
        }
    }

    private DateOnly Today => DateOnly.FromDateTime(portal.Now.UtcDateTime);
}
