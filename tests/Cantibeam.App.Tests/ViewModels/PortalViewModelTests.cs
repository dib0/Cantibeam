using System.Net;
using Cantibeam.App.Services;
using Cantibeam.App.ViewModels;
using Cantibeam.Core.Schedules;
using Cantibeam.Sync.Client;
using Cantibeam.Sync.Contracts;

namespace Cantibeam.App.Tests.ViewModels;

public sealed class PortalViewModelTests
{
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Today);

    private static PortalConnection Connection(MainHarness h) => h.Composition.Get<PortalConnection>();

    /// <summary>Links the app the way a user does: Tools > Portal, type the address, Link, approve in the "browser".</summary>
    private static async Task<PortalViewModel> LinkAsync(MainHarness h)
    {
        h.Dialogs.OpenWebPage = authorize => FakePortal.ApproveAsync(authorize);
        PortalViewModel? shown = null;
        h.Dialogs.Portal = async vm =>
        {
            shown = vm;
            await vm.LoadCommand.ExecuteAsync(null);
            vm.Address = "portal.example.org";
            await vm.LinkCommand.ExecuteAsync(null);
        };
        await h.Vm.ShowPortalCommand.ExecuteAsync(null);
        return shown!;
    }

    /// <summary>A real schedule file, as the portal would send it.</summary>
    private static async Task<byte[]> PackageAsync(MainHarness h, string title)
    {
        var path = h.Data.File("package" + ScheduleFile.Extension);
        var schedule = new Schedule();
        schedule.Items.Add(new TextItem(title, "Welcome"));
        await ScheduleFile.SaveAsync(schedule, path, embedMedia: true, TestContext.Current.CancellationToken);
        return await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
    }

    [Fact]
    public Task Linking_stores_the_address_and_a_protected_token_and_lists_schedules() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        Assert.Equal(Loc.T("Portal: not linked"), h.Vm.PortalStatus);
        h.Portal.Schedules.Add(new ScheduleSummaryDto(Guid.NewGuid(), Today.AddDays(3), "Advent", ScheduleStatus.Draft, DateTimeOffset.UtcNow, 4));

        var vm = await LinkAsync(h);

        Assert.True(vm.IsLinked);
        Assert.False(vm.IsNotLinked);
        Assert.Equal("St. Example", vm.Organisation);
        Assert.Equal("https://portal.example.org/", h.Settings.PortalAddress);
        Assert.StartsWith("refresh-", h.Settings.PortalTokenValue, StringComparison.Ordinal);
        Assert.DoesNotContain("refresh-", h.Settings.PortalToken, StringComparison.Ordinal);
        Assert.Contains("Advent", Assert.Single(vm.Schedules).Label, StringComparison.Ordinal);
        Assert.Contains(Loc.T("draft"), vm.Schedules[0].ToString(), StringComparison.Ordinal);

        // The sync started at once.
        await UI.WaitFor(() => h.Vm.PortalStatus.StartsWith(Loc.F("Portal: synced at {0}", string.Empty), StringComparison.Ordinal), what: "first sync");
        Assert.Contains("POST /api/v1/sync/songs", h.Portal.Calls);

        // Drafts can be left out.
        vm.IncludeDrafts = false;
        await vm.FindSchedulesCommand.ExecuteAsync(null);
        Assert.Empty(vm.Schedules);
        Assert.Equal(Loc.T("No schedules on the portal in these dates."), vm.Status);
    });

    [Fact]
    public Task A_schedule_is_downloaded_into_the_folder_and_opened() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        await LinkAsync(h);
        h.Portal.Package = await PackageAsync(h, "Welcome slide");
        h.Portal.Schedules.Add(new ScheduleSummaryDto(Guid.NewGuid(), Today, "Morning", ScheduleStatus.Final, DateTimeOffset.UtcNow, 1));

        var opened = 0;
        h.Dialogs.Portal = async vm =>
        {
            vm.ScheduleOpened += (_, _) => opened++;
            await vm.LoadCommand.ExecuteAsync(null);
            Assert.NotNull(vm.SelectedSchedule);
            await vm.DownloadCommand.ExecuteAsync(null);
        };
        await h.Vm.ShowPortalCommand.ExecuteAsync(null);

        Assert.Equal(1, opened);
        Assert.Equal("Welcome slide", Assert.Single(h.Vm.ScheduleItems).Title);

        // The download showed its progress: first asking the portal, then how much has come in.
        Assert.Equal((Loc.F("Asking the portal for “{0}”...", "Morning"), null), h.Dialogs.ProgressBar[0]);
        Assert.StartsWith("Downloading “Morning”: ", h.Dialogs.ProgressBar[^1].Text, StringComparison.Ordinal);
        Assert.Equal(1, h.Dialogs.ProgressBar[^1].Fraction);
        Assert.Equal("Downloading “A”: " + 1.5.ToString("0.0", System.Globalization.CultureInfo.CurrentCulture) + " of " + 3.0.ToString("0.0", System.Globalization.CultureInfo.CurrentCulture) + " MB",
            PortalViewModel.DownloadLine("A", new DownloadProgress(1572864, 3145728)));
        Assert.Equal("Downloading “A”: " + 1.5.ToString("0.0", System.Globalization.CultureInfo.CurrentCulture) + " MB", PortalViewModel.DownloadLine("A", new DownloadProgress(1572864, null)));
        Assert.True(File.Exists(Path.Combine(h.Settings.PortalDownloadFolderOrDefault, $"{Today:yyyy-MM-dd} Morning{ScheduleFile.Extension}")));
    });

    [Fact]
    public Task The_open_schedule_is_sent_only_on_request_and_keeps_its_own_file() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        await LinkAsync(h);
        Assert.Empty(h.Portal.Uploads);

        // Nothing open: nothing to send.
        h.Dialogs.Portal = vm =>
        {
            Assert.False(vm.CanSendSchedule);
            Assert.False(vm.SendCommand.CanExecute(null));
            return Task.CompletedTask;
        };
        await h.Vm.ShowPortalCommand.ExecuteAsync(null);

        h.Vm.InsertItem(new TextItem("Notices", "Coffee after the service"), 0);
        h.Dialogs.Portal = async vm =>
        {
            Assert.True(vm.CanSendSchedule);
            Assert.Equal(Loc.T("Service"), vm.SendTitle);
            Assert.Equal(DayOfWeek.Sunday, vm.SendDate!.Value.DayOfWeek);
            vm.SendTitle = "  Advent 3  ";
            vm.SendDate = new DateTime(2026, 12, 13);
            await vm.SendCommand.ExecuteAsync(null);
            Assert.Contains("Advent 3", vm.Status, StringComparison.Ordinal);
        };
        await h.Vm.ShowPortalCommand.ExecuteAsync(null);

        var upload = Assert.Single(h.Portal.Uploads);
        Assert.Equal((new DateOnly(2026, 12, 13), "Advent 3"), (upload.Date, upload.Title));
        Assert.True(upload.Size > 0);
        Assert.Null(h.Vm.Document.FilePath);
        Assert.True(h.Vm.Document.IsModified);
    });

    [Fact]
    public Task Changes_to_a_schedule_from_the_portal_are_saved_back_to_it() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        await LinkAsync(h);
        h.Portal.Package = await PackageAsync(h, "Welcome slide");
        var tomorrow = Today.AddDays(1);
        var id = Guid.NewGuid();
        h.Portal.Schedules.Add(new ScheduleSummaryDto(id, tomorrow, "Evening", ScheduleStatus.Draft, DateTimeOffset.UtcNow, 1, 4));

        // Any date can be opened: tomorrow's draft here.
        h.Dialogs.Portal = async vm =>
        {
            await vm.LoadCommand.ExecuteAsync(null);
            vm.SelectedSchedule = vm.Schedules.Single(s => s.Schedule.Id == id);
            await vm.DownloadCommand.ExecuteAsync(null);
        };
        await h.Vm.ShowPortalCommand.ExecuteAsync(null);
        var link = Assert.Single(h.Settings.PortalSchedules);
        Assert.Equal((id, 4, "Evening", tomorrow, Path.GetFullPath(h.Vm.Document.FilePath!)), (link.Id, link.Version, link.Title, link.Date, link.Path));

        // A change is saved here first, then over the schedule on the portal, which then has a new version.
        h.Vm.InsertItem(new TextItem("Notices", "Coffee"), 1);
        Assert.True(h.Vm.SaveScheduleToPortalCommand.CanExecute(null));
        await h.Vm.SaveScheduleToPortalCommand.ExecuteAsync(null);
        Assert.False(h.Vm.Document.IsModified);
        Assert.Equal(2, (await ScheduleFile.LoadAsync(h.Vm.Document.FilePath!, h.Data.File("check"), TestContext.Current.CancellationToken)).Items.Count);
        var replaced = Assert.Single(h.Portal.Replacements);
        Assert.Equal((id, 4), (replaced.Id, replaced.Version));
        Assert.True(replaced.Size > 0);
        Assert.Equal(5, Assert.Single(h.Settings.PortalSchedules).Version);
        Assert.Equal(Loc.F("Saved “{0}” on the portal.", "Evening"), h.Vm.StatusText);

        // Marked ready on the portal meanwhile: saving asks first, because it puts the schedule back to draft there.
        h.Portal.Schedules[0] = h.Portal.Schedules[0] with { Status = ScheduleStatus.Final };
        h.Vm.InsertItem(new TextItem("Collection", "For the food bank"), 2);
        h.Dialogs.ConfirmResults.Enqueue(false);
        await h.Vm.SaveScheduleToPortalCommand.ExecuteAsync(null);
        Assert.Contains(h.Dialogs.Confirms, c => c.ConfirmText == Loc.T("Back to draft and save") && c.Message.Contains("Evening", StringComparison.Ordinal));
        Assert.Single(h.Portal.Replacements);
        Assert.Equal(ScheduleStatus.Final, h.Portal.Schedules[0].Status);
        h.Dialogs.ConfirmResults.Enqueue(true);
        await h.Vm.SaveScheduleToPortalCommand.ExecuteAsync(null);
        Assert.Equal(2, h.Portal.Replacements.Count);
        Assert.Equal((ScheduleStatus.Draft, 6), (h.Portal.Schedules[0].Status, Assert.Single(h.Settings.PortalSchedules).Version));
        h.Portal.Replacements.RemoveAt(1);

        // Someone changed it on the portal meanwhile: nothing is overwritten; declined, nothing is sent at all.
        h.Portal.Schedules[0] = h.Portal.Schedules[0] with { Version = 9 };
        h.Dialogs.ConfirmResults.Enqueue(false);
        await h.Vm.SaveScheduleToPortalCommand.ExecuteAsync(null);
        Assert.Contains(h.Dialogs.Confirms, c => c.Title == Loc.T("Save schedule to the portal") && c.Message.Contains("Evening", StringComparison.Ordinal));
        Assert.Single(h.Portal.Replacements);
        Assert.Empty(h.Portal.Uploads);

        // Accepted: it goes as a new draft for the same date, and further saves update that draft.
        h.Dialogs.ConfirmResults.Enqueue(true);
        await h.Vm.SaveScheduleToPortalCommand.ExecuteAsync(null);
        var upload = Assert.Single(h.Portal.Uploads);
        Assert.Equal((tomorrow, "Evening"), (upload.Date, upload.Title));
        Assert.NotEqual(id, Assert.Single(h.Settings.PortalSchedules).Id);

        // The portal could not be reached: said so.
        h.Portal.Failure = HttpStatusCode.ServiceUnavailable;
        h.Portal.Schedules.Add(new ScheduleSummaryDto(h.Settings.PortalSchedules[0].Id, tomorrow, "Evening", ScheduleStatus.Draft, DateTimeOffset.UtcNow, 2, h.Settings.PortalSchedules[0].Version));
        await h.Vm.SaveScheduleToPortalCommand.ExecuteAsync(null);
        Assert.Contains(h.Dialogs.Messages, m => m.Title == Loc.T("Could not save schedule") && m.Message == PortalViewModel.Describe(new PortalClientException(PortalFailure.Unreachable, "x")));
    });

    [Fact]
    public Task A_schedule_not_from_the_portal_opens_the_portal_window_to_send_it() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var shown = 0;
        h.Dialogs.Portal = _ =>
        {
            shown++;
            return Task.CompletedTask;
        };
        Assert.False(h.Vm.SaveScheduleToPortalCommand.CanExecute(null));
        h.Vm.InsertItem(new TextItem("Notices", "Coffee"), 0);
        Assert.True(h.Vm.SaveScheduleToPortalCommand.CanExecute(null));

        // Not linked yet.
        await h.Vm.SaveScheduleToPortalCommand.ExecuteAsync(null);
        Assert.Equal(1, shown);

        // Linked, but the schedule was never on the portal; once sent from a saved file, it is linked to that draft.
        await LinkAsync(h);
        h.Dialogs.Portal = _ =>
        {
            shown++;
            return Task.CompletedTask;
        };
        await h.Vm.SaveScheduleToPortalCommand.ExecuteAsync(null);
        Assert.Equal(2, shown);
        Assert.Empty(h.Portal.Replacements);

        var file = h.Data.File("mine" + ScheduleFile.Extension);
        await h.Vm.Document.SaveAsync(file);
        h.Dialogs.Portal = async vm =>
        {
            vm.SendTitle = "Mine";
            vm.SendDate = new DateTime(2026, 12, 27);
            await vm.SendCommand.ExecuteAsync(null);
        };
        await h.Vm.ShowPortalCommand.ExecuteAsync(null);
        var link = Assert.Single(h.Settings.PortalSchedules);
        Assert.Equal(("Mine", new DateOnly(2026, 12, 27), Path.GetFullPath(file)), (link.Title, link.Date, link.Path));
    });

    [Fact]
    public Task The_start_offers_todays_final_schedule() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        await LinkAsync(h);
        h.Portal.Package = await PackageAsync(h, "From the portal");
        h.Portal.Schedules.Add(new ScheduleSummaryDto(Guid.NewGuid(), Today, "Draft only", ScheduleStatus.Draft, DateTimeOffset.UtcNow, 1));

        // Only a draft: no question.
        await h.Vm.InitialiseAsync();
        Assert.DoesNotContain(h.Dialogs.Confirms, c => c.Title == Loc.T("Today's schedule"));

        // A final one: asked, and opened when the user agrees.
        h.Portal.Schedules.Add(new ScheduleSummaryDto(Guid.NewGuid(), Today, "Morning", ScheduleStatus.Final, DateTimeOffset.UtcNow, 1));
        h.Dialogs.ConfirmResults.Enqueue(false);
        await h.Vm.InitialiseAsync();
        Assert.Empty(h.Vm.ScheduleItems);

        h.Dialogs.ConfirmResults.Enqueue(true);
        await h.Vm.InitialiseAsync();
        Assert.Contains(h.Dialogs.Confirms, c => c.Title == Loc.T("Today's schedule") && c.Message.Contains("Morning", StringComparison.Ordinal));
        Assert.Equal("From the portal", Assert.Single(h.Vm.ScheduleItems).Title);
        Assert.Equal("Morning", Assert.Single(h.Settings.PortalSchedules).Title);

        // A broken download is reported, not thrown.
        h.Vm.Document.Replace(new Schedule());
        h.Portal.Package = [1, 2, 3];
        Directory.Delete(h.Settings.PortalDownloadFolderOrDefault, recursive: true);
        File.WriteAllText(h.Settings.PortalDownloadFolderOrDefault, "a file where the folder should be");
        h.Dialogs.ConfirmResults.Enqueue(true);
        await h.Vm.InitialiseAsync();
        Assert.Contains(h.Dialogs.Messages, m => m.Title == Loc.T("Could not open schedule"));
    });

    [Fact]
    public Task Unlinking_forgets_the_token_and_a_removed_link_is_noticed() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = await LinkAsync(h);

        h.Dialogs.ConfirmResults.Enqueue(false);
        await vm.UnlinkCommand.ExecuteAsync(null);
        Assert.True(vm.IsLinked);

        h.Dialogs.ConfirmResults.Enqueue(true);
        await vm.UnlinkCommand.ExecuteAsync(null);
        Assert.False(vm.IsLinked);
        Assert.Null(h.Settings.PortalToken);
        Assert.False(h.Portal.Linked);
        Assert.Empty(vm.Schedules);
        await UI.WaitFor(() => h.Vm.PortalStatus == Loc.T("Portal: not linked"), what: "status after unlinking");

        // Linked again, then removed by the owner on the portal: the next sync says so.
        vm = await LinkAsync(h);
        h.Portal.Linked = false;
        await vm.SyncNowCommand.ExecuteAsync(null);
        Assert.False(vm.IsLinked);
        Assert.Null(h.Settings.PortalTokenValue);
        Assert.Contains(Loc.T("Portal: not linked"), vm.Status, StringComparison.Ordinal);

        // Not linked: the status bar button opens the Portal window instead.
        var shown = h.Dialogs.PortalShown;
        await h.Vm.SyncPortalCommand.ExecuteAsync(null);
        Assert.Equal(shown + 1, h.Dialogs.PortalShown);
    });

    [Fact]
    public Task Failures_are_explained_in_words() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();

        // Declined in the browser.
        h.Dialogs.OpenWebPage = authorize => FakePortal.ApproveAsync(authorize, allow: false);
        PortalViewModel? vm = null;
        h.Dialogs.Portal = async shown =>
        {
            vm = shown;
            shown.Address = "   ";
            Assert.False(shown.LinkCommand.CanExecute(null));
            shown.Address = "ftp://example.org";
            await shown.LinkCommand.ExecuteAsync(null);
            Assert.Equal(Loc.T("Enter the portal's address, such as portal.cantibeam.com."), shown.Status);
            shown.Address = "portal.example.org";
            await shown.LinkCommand.ExecuteAsync(null);
        };
        await h.Vm.ShowPortalCommand.ExecuteAsync(null);
        Assert.False(vm!.IsLinked);
        Assert.StartsWith(Loc.F("The portal refused this: {0}", string.Empty), vm.Status, StringComparison.Ordinal);

        vm = await LinkAsync(h);
        h.Portal.Failure = HttpStatusCode.InternalServerError;
        await vm.FindSchedulesCommand.ExecuteAsync(null);
        Assert.Equal(Loc.T("The portal could not be reached. Check the address and the internet connection, and try again."), vm.Status);
        await h.Vm.SyncPortalCommand.ExecuteAsync(null);
        Assert.StartsWith(Loc.F("The sync with the portal failed: {0}", string.Empty), h.Vm.StatusText, StringComparison.Ordinal);
        Assert.Equal(Loc.T("Portal: not synced, tried again in 10 minutes"), PortalViewModel.SyncLine(Connection(h).Sync));
        await vm.SyncNowCommand.ExecuteAsync(null);
        Assert.Contains("500", vm.Status, StringComparison.Ordinal);

        Assert.Equal(Loc.T("This app is no longer linked to the portal. Link it again."), PortalViewModel.Describe(new PortalClientException(PortalFailure.Unlinked, "x")));
    });

    [Fact]
    public Task The_download_folder_can_be_changed() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var folder = Path.Combine(h.Data.Root, "elsewhere");
        h.Dialogs.PickFolderResults.Enqueue(null);
        h.Dialogs.PickFolderResults.Enqueue(folder);
        h.Dialogs.Portal = async vm =>
        {
            await vm.ChooseFolderCommand.ExecuteAsync(null);
            Assert.NotEqual(folder, vm.DownloadFolder);
            await vm.ChooseFolderCommand.ExecuteAsync(null);
            Assert.Equal(folder, vm.DownloadFolder);
        };
        await h.Vm.ShowPortalCommand.ExecuteAsync(null);
        Assert.Equal(folder, h.Settings.PortalDownloadFolder);

        h.Settings.PortalDownloadFolder = null;
        Assert.Equal(Core.Settings.AppSettings.DefaultPortalDownloadFolder, h.Settings.PortalDownloadFolderOrDefault);
        // Documents\Cantibeam on Windows; on Linux the documents folder may be the home folder or missing.
        var standard = Core.Settings.AppSettings.DefaultPortalDownloadFolder;
        Assert.True(Path.IsPathRooted(standard), standard);
        Assert.Equal("Cantibeam", Path.GetFileName(standard));
        if (OperatingSystem.IsWindows())
        {
            Assert.EndsWith(Path.Combine("Documents", "Cantibeam"), standard, StringComparison.OrdinalIgnoreCase);
        }
    });
}
