using Avalonia.Threading;
using Cantibeam.App.Services;
using Cantibeam.Core.Diagnostics;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;

namespace Cantibeam.App.Tests.ViewModels;

/// <summary>Things that must not go wrong during a service: errors, clearing live by mistake, editing songs.</summary>
[Collection(nameof(SerialTests))]
public sealed class LiveServiceSafetyTests
{
    [Fact]
    public Task An_error_on_the_UI_thread_is_logged_and_shown_instead_of_closing_Cantibeam() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var log = new ErrorLog(h.Data.Services.Paths.LogsDirectory);
        ErrorHandling.Install(log, Dispatcher.UIThread);
        try
        {
            Assert.Same(log, ErrorHandling.Log);
            Dispatcher.UIThread.Post(() => throw new InvalidOperationException("The database is locked."));
            UI.Pump();
        }
        finally
        {
            ErrorHandling.Uninstall();
        }

        Assert.Null(ErrorHandling.Log);
        Assert.Equal("Something went wrong: The database is locked. Cantibeam kept running. Details are in the log (Help > Open log folder).", h.Vm.StatusText);
        Assert.Contains("[UI] System.InvalidOperationException: The database is locked.", await File.ReadAllTextAsync(log.CurrentFile, TestContext.Current.CancellationToken), StringComparison.Ordinal);
    });

    [Fact]
    public Task An_error_that_cannot_be_logged_is_still_shown() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var blocked = Path.Combine(h.Data.Services.Paths.Root, "blocked");
        await File.WriteAllTextAsync(blocked, "x", TestContext.Current.CancellationToken);
        ErrorHandling.Install(new ErrorLog(blocked), Dispatcher.UIThread);
        try
        {
            Dispatcher.UIThread.Post(() => throw new InvalidOperationException("Oops."));
            UI.Pump();
        }
        finally
        {
            ErrorHandling.Uninstall();
        }

        Assert.Equal("Something went wrong: Oops. Cantibeam kept running.", h.Vm.StatusText);
        Assert.Throws<ArgumentNullException>(() => ErrorHandling.Install(null!, Dispatcher.UIThread));
        Assert.Throws<ArgumentNullException>(() => ErrorHandling.Install(new ErrorLog(blocked), null!));
    });

    [Fact]
    public Task Clear_live_can_be_undone_until_something_else_goes_live() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        vm.InsertItem(new TextItem("First", "One\n\nTwo\n\nThree"), 0);
        vm.InsertItem(new TextItem("Second", "Four"), 1);
        vm.SelectedScheduleItem = vm.ScheduleItems[0];
        vm.Preview.SelectedIndex = 2;
        vm.GoLiveCommand.Execute(null);
        Assert.False(vm.UndoClearLiveCommand.CanExecute(null));

        vm.ClearLiveCommand.Execute(null);
        Assert.Null(vm.Live.Item);
        Assert.Equal("Live cleared. Press Ctrl+Z to put it back.", vm.StatusText);
        Assert.True(vm.UndoClearLiveCommand.CanExecute(null));

        vm.UndoClearLiveCommand.Execute(null);
        Assert.Same(vm.ScheduleItems[0], vm.Live.Item);
        Assert.Equal(2, vm.Live.SelectedIndex);
        Assert.False(vm.UndoClearLiveCommand.CanExecute(null));
        vm.UndoClearLiveCommand.Execute(null); // Nothing to undo: no change.
        Assert.Same(vm.ScheduleItems[0], vm.Live.Item);

        // Something else went live after the clear: the clear can no longer be undone.
        vm.ClearLiveCommand.Execute(null);
        vm.SelectedScheduleItem = vm.ScheduleItems[1];
        vm.GoLiveCommand.Execute(null);
        vm.ClearLiveCommand.Execute(null);
        vm.UndoClearLiveCommand.Execute(null);
        Assert.Same(vm.ScheduleItems[1], vm.Live.Item);

        // The item was taken out of the schedule since: nothing to put back.
        vm.ClearLiveCommand.Execute(null);
        vm.RemoveFromScheduleCommand.Execute(null);
        Assert.False(vm.UndoClearLiveCommand.CanExecute(null));
    });

    [Fact]
    public Task Editing_a_library_song_leaves_a_different_schedule_song_with_the_same_id_alone() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        var grace = await h.AddSongToScheduleAsync("Grace");

        // From another computer's schedule: the same database id, but another song, and it is live.
        var foreign = new SongItem(new Song { Id = grace.Id, Title = "Foreign song", Lyrics = "Verse 1\nAbroad" });
        vm.InsertItem(foreign, 1);
        vm.SelectedScheduleItem = foreign;
        vm.GoLiveCommand.Execute(null);
        h.Dialogs.EditSong = song =>
        {
            var edited = song.Clone();
            edited.Title = "Amazing Grace";
            edited.Lyrics = "Verse 1\nNew words";
            return edited;
        };

        await h.SelectLibrarySongAsync("Grace");
        await vm.EditSelectedSongCommand.ExecuteAsync(null);

        Assert.Equal("Amazing Grace", ((SongItem)vm.ScheduleItems[0]).Song.Title);
        Assert.Equal("Foreign song", foreign.Song.Title);
        Assert.Equal("Abroad", vm.Live.Slides.Single().PreviewText);
    });
}
