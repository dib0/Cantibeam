using Cantibeam.App.ViewModels;
using Cantibeam.Core.Schedules;

namespace Cantibeam.App.Tests.ViewModels;

public sealed class ItemEditorViewModelTests
{
    [Fact]
    public void An_announcement_needs_text()
    {
        var vm = new AnnouncementViewModel("Notices", "   ");
        Assert.Equal("Notices", vm.Title);
        Assert.False(vm.IsValid);
        vm.Text = "Coffee after the service";
        Assert.True(vm.IsValid);
        Assert.False(vm.HasBackground);
        Assert.Equal("The theme's background", vm.BackgroundDescription);
    }

    [Fact]
    public void A_ready_made_text_fills_in_the_announcement()
    {
        var vm = new AnnouncementViewModel("Notices", "Coffee");
        Assert.Equal(["Votum and greeting", "Collection", "Blessing"], vm.ReadyTexts.Select(r => r.Name));
        vm.SelectedReadyText = vm.ReadyTexts[2];
        Assert.Equal("Blessing", vm.Title);
        Assert.StartsWith("The LORD bless thee, and keep thee:\n", vm.Text, StringComparison.Ordinal);
        vm.SelectedReadyText = null;
        Assert.Equal("Blessing", vm.Title);
    }

    [Fact]
    public async Task An_announcement_background_is_chosen_and_removed()
    {
        var asked = new List<(string Title, string[] Patterns)>();
        var answers = new Queue<string?>(["/media/sunrise.jpg", null, "/media/waves.mp4"]);
        var vm = new AnnouncementViewModel("Notices", "Coffee")
        {
            OpenFile = (title, filter) =>
            {
                asked.Add((title, filter.Patterns));
                return Task.FromResult(answers.Dequeue());
            },
        };

        await vm.ChooseBackgroundPictureCommand.ExecuteAsync(null);
        Assert.True(vm.HasBackground);
        Assert.Equal("/media/sunrise.jpg", vm.BackgroundPath);
        Assert.Equal("Image: sunrise.jpg", vm.BackgroundDescription);

        // Cancelling the file dialog keeps the background.
        await vm.ChooseBackgroundVideoCommand.ExecuteAsync(null);
        Assert.Equal("sunrise.jpg", vm.BackgroundName);

        await vm.ChooseBackgroundVideoCommand.ExecuteAsync(null);
        Assert.Equal("Video: waves.mp4", vm.BackgroundDescription);
        Assert.Equal(["Background image", "Background video", "Background video"], asked.Select(a => a.Title));
        Assert.Contains("*.png", asked[0].Patterns);
        Assert.Contains("*.mp4", asked[1].Patterns);

        vm.RemoveBackgroundCommand.Execute(null);
        Assert.False(vm.HasBackground);
        Assert.Null(vm.BackgroundName);
    }

    [Fact]
    public async Task An_announcement_keeps_the_name_its_background_was_chosen_under()
    {
        var vm = new AnnouncementViewModel("Notices", "Coffee", "/embedded/0a1b2c.png", "sunrise.png");
        Assert.Equal("Image: sunrise.png", vm.BackgroundDescription);
        Assert.Equal("0a1b2c.png", new AnnouncementViewModel("Notices", "Coffee", "/embedded/0a1b2c.png").BackgroundName);
        Assert.False(new AnnouncementViewModel("Notices", "Coffee", string.Empty).HasBackground);

        // Without a file dialog nothing changes.
        await vm.ChooseBackgroundPictureCommand.ExecuteAsync(null);
        Assert.Equal("sunrise.png", vm.BackgroundName);
    }

    [Fact]
    public void A_countdown_round_trips_a_duration_and_clamps_it()
    {
        var vm = new CountdownViewModel("  Start  ", new CountdownSpec { Duration = TimeSpan.FromMinutes(10), Text = "In {time}", FinishedText = "Now" });
        Assert.False(vm.UseTimeOfDay);
        Assert.True(vm.UseDuration);
        Assert.Equal(10m, vm.Minutes);
        Assert.Equal("Start", vm.ResolvedTitle);
        Assert.Contains("{time}", vm.PlaceholderHelp, StringComparison.Ordinal);

        var spec = vm.ToSpec();
        Assert.Equal(TimeSpan.FromMinutes(10), spec.Duration);
        Assert.Null(spec.Until);
        Assert.Equal("In {time}", spec.Text);
        Assert.Equal("Now", spec.FinishedText);

        vm.Minutes = 5000;
        Assert.Equal(TimeSpan.FromMinutes(600), vm.ToSpec().Duration);
        vm.Minutes = null;
        Assert.Equal(TimeSpan.FromMinutes(5), vm.ToSpec().Duration);

        vm.Title = " ";
        Assert.Equal("Countdown", vm.ResolvedTitle);
    }

    [Fact]
    public void A_countdown_to_a_time_of_day()
    {
        var vm = new CountdownViewModel("Start", new CountdownSpec { Until = new TimeOnly(10, 30), Text = null!, FinishedText = null! });
        Assert.True(vm.UseTimeOfDay);
        Assert.Equal(new TimeSpan(10, 30, 0), vm.TimeOfDay);
        var spec = vm.ToSpec();
        Assert.Equal(new TimeOnly(10, 30), spec.Until);
        Assert.Null(spec.Duration);
        Assert.Equal(string.Empty, spec.Text);
        Assert.Equal(string.Empty, spec.FinishedText);

        vm.TimeOfDay = null;
        Assert.Equal(new TimeOnly(10, 0), vm.ToSpec().Until);

        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        vm.UseDuration = true;
        Assert.False(vm.UseTimeOfDay);
        Assert.Contains(nameof(CountdownViewModel.UseDuration), changed);
    }

    [Fact]
    public void A_new_countdown_to_a_time_starts_at_the_next_quarter_hour()
    {
        var vm = new CountdownViewModel("x", new CountdownSpec());
        var minutes = vm.TimeOfDay!.Value.Minutes;
        Assert.Equal(0, minutes % 15);
        Assert.Equal(5m, vm.Minutes);
    }

    [Fact]
    public Task Notices_are_added_removed_and_cleared_on_the_board() => UI.Run(() =>
    {
        var board = new NoticeBoard();
        using var vm = new NoticesViewModel(board);
        Assert.False(vm.AddCommand.CanExecute(null));
        Assert.False(vm.RemoveCommand.CanExecute(null));

        vm.NewText = "Car with lights on";
        vm.Repeats = 500;
        Assert.True(vm.AddCommand.CanExecute(null));
        vm.AddCommand.Execute(null);
        UI.Pump();
        Assert.Equal(string.Empty, vm.NewText);
        var notice = Assert.Single(vm.Notices);
        Assert.Equal(99, notice.Repeats);

        vm.NewText = "Second";
        vm.Repeats = null;
        vm.AddCommand.Execute(null);
        UI.Pump();
        Assert.Equal(2, vm.Notices.Count);
        Assert.Equal(0, vm.Notices[1].Repeats);

        vm.Selected = vm.Notices[1];
        UI.Pump();
        Assert.Same(board.Notices[1], vm.Selected);
        vm.RemoveCommand.Execute(null);
        UI.Pump();
        Assert.Single(vm.Notices);
        Assert.Null(vm.Selected);

        vm.Selected = vm.Notices[0];
        board.Add("Third", 1);
        UI.Pump();
        Assert.Same(vm.Notices[0], vm.Selected);

        vm.ClearAllCommand.Execute(null);
        UI.Pump();
        Assert.Empty(vm.Notices);
        Assert.Empty(board.Notices);
    });

    [Fact]
    public Task Notices_stop_following_the_board_when_disposed() => UI.Run(() =>
    {
        var board = new NoticeBoard();
        var vm = new NoticesViewModel(board);
        UI.Pump();
        vm.Dispose();
        board.Add("Late", 1);
        UI.Pump();
        Assert.Empty(vm.Notices);
    });
}
