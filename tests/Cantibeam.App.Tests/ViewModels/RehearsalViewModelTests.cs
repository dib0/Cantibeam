using Cantibeam.App.ViewModels;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;

namespace Cantibeam.App.Tests.ViewModels;

/// <summary>Rehearsal mode: going through the service with a clock, and the report at the end.</summary>
public sealed class RehearsalViewModelTests
{
    private DateTime _now = new(2026, 12, 20, 9, 0, 0, DateTimeKind.Utc);

    private void Wait(int seconds) => _now = _now.AddSeconds(seconds);

    private RehearsalViewModel Rehearsal(IReadOnlyList<ScheduleItem> items, Func<Slide, bool>? overflows = null, IReadOnlyList<CheckFinding>? check = null) => new(new RehearsalSetup
    {
        Items = items,
        SlidesOf = i => i.BuildSlides(new SlideOptions()),
        ThemeOf = _ => null,
        ServiceCheck = () => Task.FromResult(check ?? []),
        Overflows = (slide, _) => overflows?.Invoke(slide) ?? false,
        Title = "Sunday",
        AspectRatio = 4.0 / 3,
        Now = () => _now,
    });

    private static readonly SongItem Psalm = new(new Song { Title = "Psalm 42", Lyrics = "Verse 1\nOne\n\nVerse 2\nTwo\n\nVerse 3\nThree" });

    [Fact]
    public async Task Each_item_gets_the_time_spent_on_it_and_the_report_says_so()
    {
        var welcome = new TextItem("Welcome", "Good morning");
        var blessing = new TextItem("Blessing", "Go in peace");
        var vm = Rehearsal([welcome, Psalm, blessing], overflows: s => s.Lines.Contains("Two"));
        Assert.Equal(1440, vm.SlideWidth);
        Assert.Same(welcome, vm.Current?.Item);
        Assert.True(vm.Current!.IsCurrent);
        Assert.Equal("1 (1 of 1)", vm.SlideText);
        Assert.Equal("▶ Psalm 42", vm.NextText);
        Assert.False(vm.PreviousCommand.CanExecute(null));

        Wait(30);
        vm.NextCommand.Execute(null);
        Assert.Same(Psalm, vm.Current?.Item);
        Assert.False(vm.Items[0].IsCurrent);
        Assert.Equal("Verse 1 (1 of 3)", vm.SlideText);
        Assert.Equal("Two", vm.NextText);
        Assert.Equal("0:30", vm.Items[0].TimeText);
        Assert.Equal(string.Empty, vm.Items[2].TimeText);

        // A break does not count.
        Wait(60);
        vm.PauseCommand.Execute(null);
        Assert.False(vm.IsRunning);
        Assert.Equal("Go on", vm.PauseText);
        Wait(600);
        vm.Tick();
        vm.PauseCommand.Execute(null);
        Assert.Equal("Pause", vm.PauseText);
        Wait(20);
        vm.NextCommand.Execute(null);
        Assert.Equal(1, vm.SlideIndex);
        vm.PreviousCommand.Execute(null);
        Assert.Equal(0, vm.SlideIndex);
        vm.Tick();
        Assert.Equal("1:20", vm.Items[1].TimeText);
        Assert.Equal("1:50", vm.TotalText);

        // Back from the first slide of an item goes to the last slide of the one before.
        vm.PreviousCommand.Execute(null);
        Assert.Same(welcome, vm.Current?.Item);
        vm.GoToCommand.Execute(vm.Items[1]);
        vm.GoToCommand.Execute(vm.Items[1]);
        vm.GoToCommand.Execute(null);
        Assert.Equal(0, vm.SlideIndex);

        // The end: the report has the times, the slide that does not fit and the song without a CCLI number.
        await vm.FinishCommand.ExecuteAsync(null);
        Assert.True(vm.IsFinished);
        Assert.False(vm.IsRehearsing);
        Assert.Equal(
            ["Psalm 42: the text of Verse 2 does not fit on the projector, even at the smallest font size. Split the slide or shorten the text.",
             "Psalm 42: has no CCLI song number, so it is not counted in the CCLI report."],
            vm.Findings.Select(f => f.Message));
        Assert.Equal("No problems. Warnings: 2.", vm.Summary);
        Assert.Contains("Total time: 1:50 for 3 items, of which 1 not reached.", vm.ReportText, StringComparison.Ordinal);
        Assert.Contains("Psalm 42  (2 of 3 slides)", vm.ReportText, StringComparison.Ordinal);
        Assert.Contains("Blessing  (not reached)", vm.ReportText, StringComparison.Ordinal);

        // The clock stays still after the end, until the rehearsal goes on.
        Wait(300);
        vm.Tick();
        Assert.Equal("1:50", vm.TotalText);
        vm.ResumeCommand.Execute(null);
        Assert.True(vm.IsRehearsing);
        Wait(10);
        vm.Tick();
        Assert.Equal("2:00", vm.TotalText);
    }

    [Fact]
    public async Task The_report_goes_to_the_item_a_finding_is_about()
    {
        var gone = new TextItem("Gone", "x");
        var vm = Rehearsal([gone], check: [new CheckFinding(CheckLevel.Error, "Gone: the file x.png was not found.", gone)]);
        Assert.Equal("End of the service", vm.NextText);
        Assert.False(vm.NextCommand.CanExecute(null));
        await vm.FinishCommand.ExecuteAsync(null);
        Assert.StartsWith("Problems: 1", vm.Summary, StringComparison.Ordinal);
        Assert.False(vm.GoToItemCommand.CanExecute(null));
        var closed = false;
        vm.CloseRequested += (_, _) => closed = true;
        vm.SelectedFinding = vm.Findings[0];
        vm.GoToItemCommand.Execute(null);
        Assert.True(closed);
        Assert.Same(gone, vm.Chosen);
    }

    [Fact]
    public void An_empty_schedule_or_an_item_without_slides()
    {
        var empty = Rehearsal([]);
        Assert.Null(empty.Current);
        Assert.False(empty.NextCommand.CanExecute(null));
        empty.NextCommand.Execute(null);
        Assert.Null(empty.Current);

        var nothing = new SongItem(new Song { Title = "Empty" });
        var vm = Rehearsal([nothing]);
        Assert.Equal("No slides", vm.SlideText);
        Assert.Null(vm.CurrentSlide);
        Assert.Equal(1, vm.Items[0].SlidesShown);
    }
}
