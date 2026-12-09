using Cantibeam.App.ViewModels;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;

namespace Cantibeam.App.Tests.ViewModels;

public class SongUsageViewModelTests
{
    [Fact]
    public Task Songs_going_live_are_logged_unless_turned_off() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        var song = new Song { Title = "Amazing Grace", Ccli = "22025", Lyrics = "Verse 1\nAmazing grace" };
        song.Id = await h.Data.Services.Songs.SaveAsync(song, TestContext.Current.CancellationToken);
        vm.InsertItem(new SongItem(song), 0);
        vm.InsertItem(new TextItem("Welcome", "Hello everyone"), 1);
        vm.SelectedScheduleItem = vm.ScheduleItems[0];
        vm.GoLiveCommand.Execute(null);
        await vm.SongUseRecorded;
        vm.SelectedScheduleItem = vm.ScheduleItems[1];
        vm.GoLiveCommand.Execute(null);

        var today = new DateTimeOffset(DateTime.Today);
        var uses = await h.Data.Services.Songs.GetUsesAsync(today, today.AddDays(1), TestContext.Current.CancellationToken);
        Assert.Equal("Amazing Grace", Assert.Single(uses).Title);

        await h.Data.Services.Songs.ClearUsesAsync(TestContext.Current.CancellationToken);
        h.Settings.LogSongUsage = false;
        vm.SelectedScheduleItem = vm.ScheduleItems[0];
        vm.GoLiveCommand.Execute(null);
        await vm.SongUseRecorded;
        Assert.Empty(await h.Data.Services.Songs.GetUsesAsync(today, today.AddDays(1), TestContext.Current.CancellationToken));

        await vm.ShowSongUsageCommand.ExecuteAsync(null);
        Assert.Equal(1, h.Dialogs.SongUsageShown);
    });

    [Fact]
    public Task The_report_loads_a_period_exports_csv_and_clears_after_asking() => UI.Run(async () =>
    {
        using var data = await TestData.CreateAsync();
        var songs = data.Services.Songs;
        var ct = TestContext.Current.CancellationToken;
        await songs.RecordUseAsync(new Song { Title = "Amazing Grace", Ccli = "22025" }, DateTimeOffset.Now.AddDays(-3), ct);
        await songs.RecordUseAsync(new Song { Title = "Amazing Grace", Ccli = "22025" }, DateTimeOffset.Now.AddDays(-1), ct);
        await songs.RecordUseAsync(new Song { Title = "Old Song" }, DateTimeOffset.Now.AddYears(-1), ct);
        var dialogs = new FakeDialogs();
        var vm = new SongUsageViewModel(songs, dialogs, " 123456 ");
        Assert.Equal("Report these songs on the CCLI website with licence number 123456.", vm.LicenceText);
        Assert.StartsWith("Fill in", new SongUsageViewModel(songs, dialogs, "").LicenceText, StringComparison.Ordinal);

        await vm.LoadCommand.ExecuteAsync(null);
        var row = Assert.Single(vm.Rows);
        Assert.Equal(2, row.Times);
        Assert.Equal("Songs: 1, times used: 2", vm.Total);

        // Dates the wrong way round are swapped; a wider period finds the old song too.
        vm.From = DateTime.Today;
        vm.To = DateTime.Today.AddYears(-2);
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.Rows.Count);

        var file = data.File("usage.csv");
        dialogs.SaveFileResults.Enqueue(file);
        await vm.ExportCommand.ExecuteAsync(null);
        var bytes = await File.ReadAllBytesAsync(file, ct);
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        Assert.Contains("\"Amazing Grace\",\"\",\"22025\"", System.Text.Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);

        // A file that cannot be written is said, not thrown.
        dialogs.SaveFileResults.Enqueue(data.Root);
        await vm.ExportCommand.ExecuteAsync(null);
        Assert.Contains(dialogs.Messages, m => m.Message.StartsWith("The file could not be saved", StringComparison.Ordinal));
        await vm.ExportCommand.ExecuteAsync(null); // cancelled: nothing happens

        dialogs.ConfirmResults.Enqueue(false);
        await vm.ClearCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.Rows.Count);
        dialogs.ConfirmResults.Enqueue(true);
        await vm.ClearCommand.ExecuteAsync(null);
        Assert.Empty(vm.Rows);
        Assert.False(vm.ExportCommand.CanExecute(null));
    });
}
