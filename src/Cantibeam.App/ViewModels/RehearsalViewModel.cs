using System.Collections.ObjectModel;
using Cantibeam.App.Services;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Themes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cantibeam.App.ViewModels;

/// <summary>A schedule item in a rehearsal: its slides, and how long it has taken so far.</summary>
public sealed partial class RehearsalItem(ScheduleItem item, IReadOnlyList<Slide> slides) : ObservableObject
{
    private readonly HashSet<int> _shown = [];

    public ScheduleItem Item { get; } = item;

    public string Title => Item.Title;

    public IReadOnlyList<Slide> Slides { get; } = slides;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TimeText))]
    public partial TimeSpan Time { get; set; }

    public string TimeText => Time == TimeSpan.Zero && _shown.Count == 0 ? string.Empty : RehearsalReport.Duration(Time);

    [ObservableProperty]
    public partial bool IsCurrent { get; set; }

    public int SlidesShown => _shown.Count;

    internal void MarkShown(int index)
    {
        if (_shown.Add(index))
        {
            OnPropertyChanged(nameof(SlidesShown));
            OnPropertyChanged(nameof(TimeText));
        }
    }

    public RehearsalTime ToTime() => new(Item, Time, SlidesShown, Slides.Count);
}

/// <summary>What a rehearsal needs from the program.</summary>
public sealed record RehearsalSetup
{
    public required IReadOnlyList<ScheduleItem> Items { get; init; }

    public required Func<ScheduleItem, IReadOnlyList<Slide>> SlidesOf { get; init; }

    public required Func<ScheduleItem, Theme?> ThemeOf { get; init; }

    /// <summary>The pre-service check, run again for the report.</summary>
    public required Func<Task<IReadOnlyList<CheckFinding>>> ServiceCheck { get; init; }

    /// <summary>Whether a slide's text does not fit on the projector even at the smallest font size.</summary>
    public required Func<Slide, Theme?, bool> Overflows { get; init; }

    public string Title { get; init; } = string.Empty;

    /// <summary>The projector's width divided by its height, for the preview.</summary>
    public double AspectRatio { get; init; } = 16.0 / 9;

    public double MinFontSize { get; init; } = 24;

    public double MaxFontSize { get; init; } = 90;

    /// <summary>The clock; UTC.</summary>
    public Func<DateTime> Now { get; init; } = () => DateTime.UtcNow;
}

/// <summary>
/// Rehearsal mode: the whole service gone through on this computer's screen, never on the projector, with the time
/// every item takes; at the end a report of what the pre-service check finds plus slides that do not fit, songs
/// without a CCLI number and verses a song does not have.
/// </summary>
public sealed partial class RehearsalViewModel : ViewModelBase
{
    private readonly RehearsalSetup _setup;
    private DateTime? _since;

    public RehearsalViewModel(RehearsalSetup setup)
    {
        ArgumentNullException.ThrowIfNull(setup);
        _setup = setup;
        foreach (var item in setup.Items)
        {
            Items.Add(new RehearsalItem(item, setup.SlidesOf(item)));
        }

        Started = setup.Now();
        if (Items.Count > 0)
        {
            Show(Items[0], 0);
        }
    }

    public ObservableCollection<RehearsalItem> Items { get; } = [];

    public ObservableCollection<CheckFinding> Findings { get; } = [];

    /// <summary>The preview's width at a height of 1080, as on the projector.</summary>
    public double SlideWidth => Math.Round(1080 * Math.Clamp(_setup.AspectRatio, 0.5, 4));

    public double MinFontSize => _setup.MinFontSize;

    public double MaxFontSize => _setup.MaxFontSize;

    public DateTime Started { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextCommand), nameof(PreviousCommand))]
    public partial RehearsalItem? Current { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextCommand), nameof(PreviousCommand))]
    public partial int SlideIndex { get; private set; }

    [ObservableProperty]
    public partial Slide? CurrentSlide { get; private set; }

    [ObservableProperty]
    public partial Theme? CurrentTheme { get; private set; }

    /// <summary>"Verse 2 (3 of 5)", for under the preview.</summary>
    [ObservableProperty]
    public partial string SlideText { get; private set; } = string.Empty;

    /// <summary>The first line of the next slide, or the next item's title.</summary>
    [ObservableProperty]
    public partial string NextText { get; private set; } = string.Empty;

    /// <summary>Whether the clock is running; it starts at once and stops for a break.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PauseText))]
    public partial bool IsRunning { get; private set; } = true;

    public string PauseText => IsRunning ? Loc.T("Pause") : Loc.T("Go on");

    [ObservableProperty]
    public partial string TotalText { get; private set; } = "0:00";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRehearsing))]
    public partial bool IsFinished { get; private set; }

    public bool IsRehearsing => !IsFinished;

    [ObservableProperty]
    public partial bool IsChecking { get; private set; }

    [ObservableProperty]
    public partial string ReportText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string Summary { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(GoToItemCommand))]
    public partial CheckFinding? SelectedFinding { get; set; }

    /// <summary>The schedule item to select after the window closes, when the user asked to go to one.</summary>
    public ScheduleItem? Chosen { get; private set; }

    public event EventHandler? CloseRequested;

    private bool CanNext() => Current is { } current && (SlideIndex < current.Slides.Count - 1 || Items.IndexOf(current) < Items.Count - 1);

    private bool CanPrevious() => Current is { } current && (SlideIndex > 0 || Items.IndexOf(current) > 0);

    [RelayCommand(CanExecute = nameof(CanNext))]
    private void Next()
    {
        if (Current is not { } current)
        {
            return;
        }

        if (SlideIndex < current.Slides.Count - 1)
        {
            Show(current, SlideIndex + 1);
        }
        else if (Items.IndexOf(current) is var i && i < Items.Count - 1)
        {
            Show(Items[i + 1], 0);
        }
    }

    [RelayCommand(CanExecute = nameof(CanPrevious))]
    private void Previous()
    {
        if (Current is not { } current)
        {
            return;
        }

        if (SlideIndex > 0)
        {
            Show(current, SlideIndex - 1);
        }
        else if (Items.IndexOf(current) is var i && i > 0)
        {
            var previous = Items[i - 1];
            Show(previous, Math.Max(0, previous.Slides.Count - 1));
        }
    }

    /// <summary>Jumps to an item, as when the service leaves out a part.</summary>
    [RelayCommand]
    private void GoTo(RehearsalItem? item)
    {
        if (item is not null && !ReferenceEquals(item, Current))
        {
            Show(item, 0);
        }
    }

    [RelayCommand]
    private void Pause()
    {
        Tick();
        IsRunning = !IsRunning;
        _since = IsRunning ? _setup.Now() : null;
    }

    /// <summary>Adds the time since the last tick to the current item; called every second, and on every move.</summary>
    public void Tick()
    {
        var now = _setup.Now();
        if (IsRunning && !IsFinished && Current is { } current && _since is { } since)
        {
            current.Time += now - since;
            _since = now;
        }

        TotalText = RehearsalReport.Duration(Items.Aggregate(TimeSpan.Zero, (sum, i) => sum + i.Time));
    }

    private void Show(RehearsalItem item, int index)
    {
        Tick();
        if (Current is { } old && !ReferenceEquals(old, item))
        {
            old.IsCurrent = false;
        }

        Current = item;
        item.IsCurrent = true;
        SlideIndex = index;
        CurrentTheme = _setup.ThemeOf(item.Item);
        CurrentSlide = index < item.Slides.Count ? item.Slides[index] : null;
        if (CurrentSlide is not null || item.Slides.Count == 0)
        {
            item.MarkShown(index);
        }

        SlideText = item.Slides.Count == 0
            ? Loc.T("No slides")
            : Loc.F("{0} ({1} of {2})", string.IsNullOrWhiteSpace(CurrentSlide?.Label) ? item.Title : CurrentSlide.Label, index + 1, item.Slides.Count);
        var position = Items.IndexOf(item);
        NextText = index < item.Slides.Count - 1
            ? FirstLine(item.Slides[index + 1])
            : position < Items.Count - 1 ? "▶ " + Items[position + 1].Title : Loc.T("End of the service");
        if (IsRunning)
        {
            _since = _setup.Now();
        }
    }

    private static string FirstLine(Slide slide) =>
        slide.Lines.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l)) is { } line ? Core.Lyrics.InlineFormat.Strip(line) : slide.Label;

    /// <summary>Stops the clock and makes the report: the pre-service check, slides that do not fit, CCLI numbers, verses.</summary>
    [RelayCommand]
    public async Task FinishAsync()
    {
        Tick();
        IsFinished = true;
        IsRunning = false;
        IsChecking = true;
        try
        {
            var overflowing = new List<OverflowingSlide>();
            foreach (var item in Items)
            {
                var theme = _setup.ThemeOf(item.Item);
                for (var i = 0; i < item.Slides.Count; i++)
                {
                    if (_setup.Overflows(item.Slides[i], theme))
                    {
                        overflowing.Add(new OverflowingSlide(item.Item, i, item.Slides[i].Label));
                    }
                }
            }

            var findings = RehearsalReport.Findings(_setup.Items, overflowing, await _setup.ServiceCheck());
            Findings.Clear();
            foreach (var finding in findings)
            {
                Findings.Add(finding);
            }

            Summary = ServiceCheckViewModel.Describe(findings);
            ReportText = RehearsalReport.Text(_setup.Title, Started.ToLocalTime(), [.. Items.Select(i => i.ToTime())], findings);
        }
        finally
        {
            IsChecking = false;
        }
    }

    /// <summary>Back to rehearsing where it was, with the clock running again.</summary>
    [RelayCommand]
    private void Resume()
    {
        IsFinished = false;
        IsRunning = true;
        _since = _setup.Now();
    }

    private bool CanGoToItem() => SelectedFinding?.Item is not null;

    [RelayCommand(CanExecute = nameof(CanGoToItem))]
    private void GoToItem()
    {
        Chosen = SelectedFinding?.Item;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }
}
