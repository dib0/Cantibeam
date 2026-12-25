using System.Collections.ObjectModel;
using System.Globalization;
using Cantibeam.App.Services;
using Cantibeam.Sync.Client;
using Cantibeam.Sync.Contracts;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cantibeam.App.ViewModels;

/// <summary>A schedule on the portal, as listed in the Portal window.</summary>
public sealed record PortalScheduleEntry(ScheduleSummaryDto Schedule)
{
    public string Label =>
        Schedule.Date.ToString("ddd d MMM yyyy", CultureInfo.CurrentCulture) + "   " + Schedule.Title
        + (Schedule.Status == ScheduleStatus.Draft ? "   (" + Loc.T("draft") + ")" : string.Empty);

    public override string ToString() => Label;
}

/// <summary>
/// Tools > Portal: link this app to a Cantibeam Portal or remove the link, sync now, choose the download folder,
/// download any schedule from the portal and send the open schedule to it.
/// </summary>
public sealed partial class PortalViewModel : ViewModelBase
{
    private readonly PortalConnection _portal;
    private readonly AppServices _services;
    private readonly IDialogService _dialogs;
    private readonly Func<string, Task> _openSchedule;
    private readonly Func<string, Task<bool>>? _saveScheduleTo;
    private readonly string? _schedulePath;

    /// <param name="openSchedule">Opens a downloaded schedule file in the app.</param>
    /// <param name="saveScheduleTo">Saves the open schedule to a file, for sending; null when there is nothing to send.</param>
    /// <param name="scheduleTitle">The open schedule's name, suggested as the title on the portal.</param>
    /// <param name="schedulePath">The open schedule's file: once sent, saving it to the portal updates that draft.</param>
    public PortalViewModel(PortalConnection portal, AppServices services, IDialogService dialogs, Func<string, Task> openSchedule, Func<string, Task<bool>>? saveScheduleTo, string? scheduleTitle, string? schedulePath = null)
    {
        _schedulePath = schedulePath;
        ArgumentNullException.ThrowIfNull(portal);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(dialogs);
        ArgumentNullException.ThrowIfNull(openSchedule);
        _portal = portal;
        _services = services;
        _dialogs = dialogs;
        _openSchedule = openSchedule;
        _saveScheduleTo = saveScheduleTo;
        Address = portal.Address ?? string.Empty;
        DownloadFolder = portal.DownloadFolder;
        var today = DateTime.Today;
        From = today;
        To = today.AddDays(42);
        SendDate = NextSunday(today);
        SendTitle = string.IsNullOrWhiteSpace(scheduleTitle) ? Loc.T("Service") : scheduleTitle.Trim();
        IsLinked = portal.IsLinked;
        Status = SyncLine(portal.Sync);
    }

    public ObservableCollection<PortalScheduleEntry> Schedules { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LinkCommand))]
    public partial string Address { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotLinked))]
    [NotifyCanExecuteChangedFor(nameof(LinkCommand), nameof(UnlinkCommand), nameof(SyncNowCommand), nameof(FindSchedulesCommand), nameof(DownloadCommand), nameof(SendCommand))]
    public partial bool IsLinked { get; private set; }

    public bool IsNotLinked => !IsLinked;

    /// <summary>The organisation the app is linked to, once known.</summary>
    [ObservableProperty]
    public partial string Organisation { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string Status { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LinkCommand), nameof(UnlinkCommand), nameof(SyncNowCommand), nameof(FindSchedulesCommand), nameof(DownloadCommand), nameof(SendCommand))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial string DownloadFolder { get; private set; }

    [ObservableProperty]
    public partial DateTime? From { get; set; }

    [ObservableProperty]
    public partial DateTime? To { get; set; }

    [ObservableProperty]
    public partial bool IncludeDrafts { get; set; } = true;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DownloadCommand))]
    public partial PortalScheduleEntry? SelectedSchedule { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    public partial DateTime? SendDate { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    public partial string SendTitle { get; set; }

    /// <summary>True when there is an open schedule to send.</summary>
    public bool CanSendSchedule => _saveScheduleTo is not null;

    /// <summary>Raised when a downloaded schedule was opened, so the window can close.</summary>
    public event EventHandler? ScheduleOpened;

    /// <summary>The status bar's words for the sync.</summary>
    public static string SyncLine(PortalSync sync)
    {
        ArgumentNullException.ThrowIfNull(sync);
        return sync.Status switch
        {
            SyncStatus.Syncing => Loc.T("Portal: syncing..."),
            SyncStatus.Synced => Loc.F("Portal: synced at {0}", sync.LastSynced?.ToLocalTime().ToString("t", CultureInfo.CurrentCulture) ?? string.Empty),
            SyncStatus.Failed => Loc.T("Portal: not synced, tried again in 10 minutes"),
            _ => Loc.T("Portal: not linked"),
        };
    }

    /// <summary>What went wrong with the portal, in the user's words.</summary>
    public static string Describe(PortalClientException ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        return ex.Failure switch
        {
            PortalFailure.Unreachable => Loc.T("The portal could not be reached. Check the address and the internet connection, and try again."),
            PortalFailure.Unlinked => Loc.T("This app is no longer linked to the portal. Link it again."),
            PortalFailure.Changed => Loc.F("Someone changed this on the portal: {0}", ex.Message),
            _ => Loc.F("The portal refused this: {0}", ex.Message),
        };
    }

    /// <summary>Loads the link's details and the schedules when the window opens.</summary>
    [RelayCommand]
    private async Task LoadAsync()
    {
        if (!IsLinked)
        {
            return;
        }

        await RunAsync(async () =>
        {
            var link = await _portal.Client!.GetLinkAsync();
            Organisation = link.OrganisationName;
            await FindAsync();
        });
    }

    private bool CanLink() => !IsBusy && !string.IsNullOrWhiteSpace(Address);

    [RelayCommand(CanExecute = nameof(CanLink))]
    private async Task LinkAsync()
    {
        if (PortalClient.ParsePortal(Address) is not { } address)
        {
            Status = Loc.T("Enter the portal's address, such as portal.cantibeam.com.");
            return;
        }

        Address = address.AbsoluteUri;
        Status = Loc.T("Sign in and approve in the browser window that opens...");
        await RunAsync(async () =>
        {
            var link = await _portal.LinkAsync(address, _dialogs.OpenWebPageAsync);
            IsLinked = true;
            Organisation = link.OrganisationName;
            await FindAsync();
            Status = Loc.F("Linked to {0}. The first sync runs now.", link.OrganisationName);
        });
    }

    private bool CanUseLink() => !IsBusy && IsLinked;

    [RelayCommand(CanExecute = nameof(CanUseLink))]
    private async Task UnlinkAsync()
    {
        if (!await _dialogs.ConfirmAsync(Loc.T("Remove link"), Loc.T("Stop syncing with the portal? Songs, Bibles and media stay on this computer."), Loc.T("Remove link")))
        {
            return;
        }

        await RunAsync(async () =>
        {
            await _portal.UnlinkAsync();
            IsLinked = false;
            Organisation = string.Empty;
            Schedules.Clear();
            Status = Loc.T("The link was removed.");
        });
    }

    [RelayCommand(CanExecute = nameof(CanUseLink))]
    private async Task SyncNowAsync()
    {
        await RunAsync(async () =>
        {
            await _portal.Sync.SyncNowAsync();
            IsLinked = _portal.IsLinked;
            Status = _portal.Sync.LastError is { } error ? SyncLine(_portal.Sync) + " (" + error + ")" : SyncLine(_portal.Sync);
        });
    }

    [RelayCommand(CanExecute = nameof(CanUseLink))]
    private Task FindSchedulesAsync() => RunAsync(FindAsync);

    private bool CanDownload() => CanUseLink() && SelectedSchedule is not null;

    /// <summary>Downloads the chosen schedule into the download folder and opens it.</summary>
    [RelayCommand(CanExecute = nameof(CanDownload))]
    private async Task DownloadAsync()
    {
        var entry = SelectedSchedule!;
        string? path = null;
        await RunAsync(async () =>
        {
            path = await DownloadWithProgressAsync(_dialogs, _portal, entry.Schedule);
            if (path is not null)
            {
                Status = Loc.F("Saved {0}.", Path.GetFileName(path));
            }
        });

        if (path is not null)
        {
            await _openSchedule(path);
            ScheduleOpened?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Downloads a schedule from the portal while a window shows how far it is. Returns the file, or null when the
    /// user cancelled. Throws <see cref="PortalClientException"/> and file errors.
    /// </summary>
    public static Task<string?> DownloadWithProgressAsync(IDialogService dialogs, PortalConnection portal, ScheduleSummaryDto schedule)
    {
        ArgumentNullException.ThrowIfNull(dialogs);
        ArgumentNullException.ThrowIfNull(portal);
        ArgumentNullException.ThrowIfNull(schedule);
        return dialogs.RunWithProgressBarAsync(Loc.T("Downloading schedule"), Loc.F("Asking the portal for “{0}”...", schedule.Title), (report, token) =>
        {
            // Not Progress<T>: that would post each report to the thread pool, and they could arrive out of order.
            var progress = new DownloadReporter(p => report(DownloadLine(schedule.Title, p), p.Total is > 0 ? (double)p.Received / p.Total.Value : null));
            return portal.DownloadScheduleAsync(schedule, progress, token);
        });
    }

    /// <summary>"Downloading “Morning service”: 3.2 of 12.5 MB", or without the total when the portal did not say it.</summary>
    internal static string DownloadLine(string title, DownloadProgress progress)
    {
        static string Megabytes(long bytes) => (bytes / 1048576d).ToString("0.0", System.Globalization.CultureInfo.CurrentCulture);
        return progress.Total is > 0
            ? Loc.F("Downloading “{0}”: {1} of {2} MB", title, Megabytes(progress.Received), Megabytes(progress.Total.Value))
            : Loc.F("Downloading “{0}”: {1} MB", title, Megabytes(progress.Received));
    }

    private sealed class DownloadReporter(Action<DownloadProgress> report) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => report(value);
    }

    private bool CanSend() => CanUseLink() && CanSendSchedule && SendDate is not null && !string.IsNullOrWhiteSpace(SendTitle);

    /// <summary>Sends the open schedule to the portal as a new draft. Only ever on this explicit request.</summary>
    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task SendAsync()
    {
        var temp = Path.Combine(Path.GetTempPath(), "cantibeam-send-" + Guid.NewGuid().ToString("N") + Core.Schedules.ScheduleFile.Extension);
        try
        {
            await RunAsync(async () =>
            {
                if (!await _saveScheduleTo!(temp))
                {
                    return;
                }

                var date = DateOnly.FromDateTime(SendDate!.Value);
                var sent = await _portal.SendScheduleAsync(_schedulePath, temp, date, SendTitle.Trim());
                await FindAsync();
                Status = Loc.F("“{0}” is on the portal as a draft for {1}.", sent.Title, sent.Date.ToString("d", CultureInfo.CurrentCulture));
            });
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>Asks for another download folder and keeps it.</summary>
    [RelayCommand]
    private async Task ChooseFolderAsync()
    {
        if (await _dialogs.PickFolderAsync(Loc.T("Folder for schedules from the portal")) is { } folder)
        {
            _services.Settings.PortalDownloadFolder = folder;
            await _services.SaveSettingsAsync();
            DownloadFolder = _portal.DownloadFolder;
        }
    }

    private async Task FindAsync()
    {
        var from = DateOnly.FromDateTime(From ?? DateTime.Today);
        var to = DateOnly.FromDateTime(To ?? DateTime.Today.AddDays(42));
        if (to < from)
        {
            (from, to) = (to, from);
        }

        var found = await _portal.Client!.ListSchedulesAsync(from, to, IncludeDrafts);
        Schedules.Clear();
        foreach (var schedule in found.OrderBy(s => s.Date).ThenBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase))
        {
            Schedules.Add(new PortalScheduleEntry(schedule));
        }

        SelectedSchedule = Schedules.FirstOrDefault();
        if (Schedules.Count == 0)
        {
            Status = Loc.T("No schedules on the portal in these dates.");
        }
    }

    // Runs portal work with the busy flag set; failures end up in Status, a lost link also clears IsLinked.
    private async Task RunAsync(Func<Task> work)
    {
        IsBusy = true;
        try
        {
            await work();
        }
        catch (PortalClientException ex)
        {
            Status = Describe(ex);
            IsLinked = _portal.IsLinked;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static DateTime NextSunday(DateTime today) => today.AddDays(((int)DayOfWeek.Sunday - (int)today.DayOfWeek + 7) % 7);
}
