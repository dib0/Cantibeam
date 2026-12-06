using Cantibeam.Core.Schedules;

namespace Cantibeam.Tests;

public sealed class CountdownAndNoticeTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-countdown-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Theory]
    [InlineData(0, "0:00")]
    [InlineData(0.2, "0:01")]
    [InlineData(65, "1:05")]
    [InlineData(3725, "1:02:05")]
    public void Formats_remaining_time_rounding_up(double seconds, string expected) =>
        Assert.Equal(expected, CountdownSpec.FormatTime(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void A_duration_counts_down_from_when_it_went_live()
    {
        var spec = new CountdownSpec { Duration = TimeSpan.FromMinutes(5), Text = "Starts in {time}", FinishedText = "Welcome!" };
        var start = new DateTime(2026, 12, 6, 9, 55, 0);

        Assert.Equal(["Starts in 5:00"], spec.Lines(spec.Remaining(null, start.AddHours(1))));
        Assert.Equal(["Starts in 3:30"], spec.Lines(spec.Remaining(start, start.AddSeconds(90))));
        Assert.Equal(["Welcome!"], spec.Lines(spec.Remaining(start, start.AddMinutes(6))));
    }

    [Fact]
    public void A_time_of_day_counts_down_to_that_time_and_text_without_placeholder_gets_its_own_line()
    {
        var spec = new CountdownSpec { Until = new TimeOnly(10, 0), Text = "Welcome\nThe service starts soon" };
        var now = new DateTime(2026, 12, 6, 9, 58, 30);
        Assert.Equal(["Welcome", "The service starts soon", "1:30"], spec.Lines(spec.Remaining(null, now)));
        Assert.Equal(TimeSpan.Zero, spec.Remaining(null, now.AddHours(1)));
    }

    [Fact]
    public async Task Countdowns_and_renamed_announcements_survive_saving()
    {
        var ct = TestContext.Current.CancellationToken;
        var schedule = new Schedule();
        schedule.Items.Add(new CountdownItem("Before service", new CountdownSpec { Duration = TimeSpan.FromMinutes(10), Text = "In {time}", FinishedText = "Now" }));
        schedule.Items.Add(new CountdownItem("Clock", new CountdownSpec { Until = new TimeOnly(10, 30) }));
        schedule.Items.Add(new TextItem("Old", "Text") { Name = "Coffee" });
        var path = Path.Combine(_dir, "s.cbschedule");
        await ScheduleFile.SaveAsync(schedule, path, embedMedia: false, ct);

        var loaded = await ScheduleFile.LoadAsync(path, Path.Combine(_dir, "media"), ct);
        var first = Assert.IsType<CountdownItem>(loaded.Items[0]);
        Assert.Equal("Before service", first.Title);
        Assert.Equal(TimeSpan.FromMinutes(10), first.Spec.Duration);
        Assert.Equal("Now", first.Spec.FinishedText);
        Assert.Equal(new TimeOnly(10, 30), Assert.IsType<CountdownItem>(loaded.Items[1]).Spec.Until);
        Assert.Equal("Coffee", loaded.Items[2].Title);
        Assert.NotNull(Assert.Single(first.BuildSlides(new SlideOptions())).Countdown);
    }

    [Fact]
    public void Notices_take_turns_and_leave_after_their_passes()
    {
        var board = new NoticeBoard();
        var once = board.Add("Car with lights on", 1);
        var always = board.Add("Coffee after the service", 0);

        Assert.Same(once, board.Current);
        board.CompletePass(once);
        Assert.Equal([always], board.Notices);
        Assert.Same(always, board.Current);

        board.CompletePass(always);
        board.CompletePass(always);
        Assert.Same(always, board.Current);
        Assert.Equal(2, always.Passes);

        // A stale pass from a notice that is no longer current changes nothing.
        board.CompletePass(once);
        Assert.Single(board.Notices);

        board.Remove(always);
        Assert.Null(board.Current);
    }
}
