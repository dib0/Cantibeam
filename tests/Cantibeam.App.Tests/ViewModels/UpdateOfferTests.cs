using Cantibeam.App.Services;

namespace Cantibeam.App.Tests.ViewModels;

public class UpdateOfferTests
{
    private static string NewerTag => $"V{UpdateChecker.CurrentVersion.Major + 1}.0";

    [Fact]
    public Task A_newer_release_is_offered_and_yes_opens_its_page() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        h.GitHub.LatestTag = NewerTag;
        Uri? opened = null;
        h.Dialogs.OpenWebPage = address => { opened = address; return Task.CompletedTask; };
        h.Dialogs.ConfirmResults.Enqueue(true);

        await h.Vm.OfferUpdateAsync();

        var question = Assert.Single(h.Dialogs.Confirms);
        Assert.Equal("Update available", question.Title);
        Assert.Contains("Download the update now?", question.Message, StringComparison.Ordinal);
        Assert.Equal("Yes", question.ConfirmText);
        Assert.Equal(new Uri($"https://github.com/dib0/Cantibeam/releases/tag/{NewerTag}"), opened);
    });

    [Fact]
    public Task No_carries_on_without_opening_anything() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        h.GitHub.LatestTag = NewerTag;
        h.Dialogs.ConfirmResults.Enqueue(false);

        await h.Vm.OfferUpdateAsync(); // the fake browser throws when it is opened

        Assert.Single(h.Dialogs.Confirms);
    });

    [Fact]
    public Task Nothing_is_asked_without_a_newer_release_or_a_network() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        h.GitHub.LatestTag = "V" + Core.Updates.UpdateCheck.Display(UpdateChecker.CurrentVersion);
        await h.Vm.OfferUpdateAsync();

        h.GitHub.LatestTag = null;
        await h.Vm.OfferUpdateAsync();

        h.GitHub.Offline = true;
        await h.Vm.OfferUpdateAsync();

        Assert.Empty(h.Dialogs.Confirms);
        Assert.Equal(3, h.GitHub.Requests.Count);
    });

    [Fact]
    public Task Switched_off_GitHub_is_not_asked() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        h.GitHub.LatestTag = NewerTag;
        h.Settings.CheckForUpdates = false;

        await h.Vm.OfferUpdateAsync();

        Assert.Empty(h.GitHub.Requests);
        Assert.Empty(h.Dialogs.Confirms);
    });
}
