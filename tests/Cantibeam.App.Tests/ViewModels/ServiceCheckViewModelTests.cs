using Cantibeam.App.ViewModels;
using Cantibeam.Core.Schedules;

namespace Cantibeam.App.Tests.ViewModels;

public class ServiceCheckViewModelTests
{
    [Fact]
    public Task The_check_flags_missing_files_and_failed_presentations_and_goes_to_the_item_chosen() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        var bad = h.Data.File("broken.pdf");
        await File.WriteAllTextAsync(bad, "not a pdf", TestContext.Current.CancellationToken);
        var gone = new ImageItem(h.Data.File("gone.png"));
        var presentation = new PresentationItem(bad);
        vm.InsertItem(new TextItem("Welcome", "Good morning"), 0);
        vm.InsertItem(gone, 1);
        vm.InsertItem(presentation, 2);

        h.Dialogs.ServiceCheckChoice = findings => findings.First(f => f.Item == presentation).Item;
        await vm.CheckServiceCommand.ExecuteAsync(null);

        var found = h.Dialogs.ServiceCheckFindings!;
        Assert.Contains(found, f => f.Item == gone && f.Level == CheckLevel.Error);
        Assert.Contains(found, f => f.Item == presentation && f.Level == CheckLevel.Error);
        Assert.Contains(found, f => f.Item is null && f.Message == "The schedule has changes that are not saved.");
        Assert.NotNull(presentation.Problem);
        Assert.Same(presentation, vm.SelectedScheduleItem);
        Assert.Equal("Problems: 2, warnings: 1. Look at them before the service.", vm.StatusText);

        // Only one screen: no projector.
        h.Projector.Screens = [new("Laptop", 1366, 768, true)];
        vm.RemoveFromScheduleCommand.Execute(null);
        vm.SelectedScheduleItem = gone;
        vm.RemoveFromScheduleCommand.Execute(null);
        var again = await vm.RunServiceCheckAsync();
        Assert.StartsWith("No projector is connected", again[0].Message, StringComparison.Ordinal);
    });

    [Fact]
    public Task The_window_model_summarises_rechecks_and_goes_to_an_item() => UI.Run(async () =>
    {
        var item = new TextItem("Welcome", "Hi");
        IReadOnlyList<CheckFinding> result = [new(CheckLevel.Warning, "Look at this", item), new(CheckLevel.Warning, "And this")];
        var vm = new ServiceCheckViewModel(() => Task.FromResult(result));
        await vm.CheckCommand.ExecuteAsync(null);
        Assert.Equal("No problems. Warnings: 2.", vm.Summary);
        Assert.False(vm.IsReady);
        Assert.False(vm.GoToItemCommand.CanExecute(null));
        vm.Selected = vm.Findings[1];
        Assert.False(vm.GoToItemCommand.CanExecute(null));
        var closed = false;
        vm.CloseRequested += (_, _) => closed = true;
        vm.Selected = vm.Findings[0];
        vm.GoToItemCommand.Execute(null);
        Assert.True(closed);
        Assert.Same(item, vm.Chosen);

        result = [];
        await vm.CheckCommand.ExecuteAsync(null);
        Assert.Empty(vm.Findings);
        Assert.True(vm.IsReady);
        Assert.Equal("Ready for the service: nothing was found that needs attention.", vm.Summary);
    });
}
