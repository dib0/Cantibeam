using Cantibeam.App.Services;
using System.Collections.ObjectModel;
using Cantibeam.Core.Schedules;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cantibeam.App.ViewModels;

/// <summary>Edits an announcement: a title for the schedule and free text; blank lines separate slides.</summary>
public sealed partial class AnnouncementViewModel : ViewModelBase
{
    public AnnouncementViewModel(string title, string text)
    {
        Title = title;
        Text = text;
    }

    [ObservableProperty] public partial string Title { get; set; }

    [ObservableProperty] public partial string Text { get; set; }

    public bool IsValid => !string.IsNullOrWhiteSpace(Text);
}

/// <summary>Edits a countdown: minutes from going live, or a time of day.</summary>
public sealed partial class CountdownViewModel : ViewModelBase
{
    public CountdownViewModel(string title, CountdownSpec spec)
    {
        Title = title;
        UseTimeOfDay = spec.Until is not null;
        Minutes = (decimal)(spec.Duration ?? TimeSpan.FromMinutes(5)).TotalMinutes;
        TimeOfDay = (spec.Until ?? NextQuarterHour()).ToTimeSpan();
        Text = spec.Text;
        FinishedText = spec.FinishedText;
    }

    [ObservableProperty] public partial string Title { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UseDuration))]
    public partial bool UseTimeOfDay { get; set; }

    public bool UseDuration
    {
        get => !UseTimeOfDay;
        set => UseTimeOfDay = !value;
    }

    [ObservableProperty] public partial decimal? Minutes { get; set; }

    [ObservableProperty] public partial TimeSpan? TimeOfDay { get; set; }

    [ObservableProperty] public partial string Text { get; set; }

    [ObservableProperty] public partial string FinishedText { get; set; }

    public string PlaceholderHelp => Loc.F("Write {0} where the remaining time goes, or leave it out to show the time below the text.", CountdownSpec.TimePlaceholder);

    public CountdownSpec ToSpec() => new()
    {
        Duration = UseTimeOfDay ? null : TimeSpan.FromMinutes((double)Math.Clamp(Minutes ?? 5, 0.25m, 600)),
        Until = UseTimeOfDay ? TimeOnly.FromTimeSpan(TimeOfDay ?? TimeSpan.FromHours(10)) : null,
        Text = Text ?? string.Empty,
        FinishedText = FinishedText ?? string.Empty,
    };

    public string ResolvedTitle => string.IsNullOrWhiteSpace(Title) ? Loc.T("Countdown") : Title.Trim();

    private static TimeOnly NextQuarterHour()
    {
        var now = DateTime.Now;
        var minutes = (now.Minute / 15 + 1) * 15;
        return new TimeOnly(now.Hour, 0).AddMinutes(minutes);
    }
}

/// <summary>Adds and removes notices scrolling over the projector.</summary>
public sealed partial class NoticesViewModel : ViewModelBase, IDisposable
{
    private readonly NoticeBoard _board;

    public NoticesViewModel(NoticeBoard board)
    {
        _board = board;
        _board.Changed += OnBoardChanged;
        Refresh();
    }

    public void Dispose() => _board.Changed -= OnBoardChanged;

    private void OnBoardChanged(object? sender, EventArgs e) => Refresh();

    public ObservableCollection<Notice> Notices { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    public partial string NewText { get; set; } = string.Empty;

    /// <summary>How often the notice scrolls past; 0 keeps it until removed.</summary>
    [ObservableProperty] public partial decimal? Repeats { get; set; } = 3;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand))]
    public partial Notice? Selected { get; set; }

    private bool CanAdd() => !string.IsNullOrWhiteSpace(NewText);

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private void Add()
    {
        _board.Add(NewText, (int)Math.Clamp(Repeats ?? 0, 0, 99));
        NewText = string.Empty;
    }

    private bool CanRemove() => Selected is not null;

    [RelayCommand(CanExecute = nameof(CanRemove))]
    private void Remove()
    {
        if (Selected is { } notice)
        {
            _board.Remove(notice);
        }
    }

    [RelayCommand]
    private void ClearAll() => _board.Clear();

    private void Refresh()
    {
        // The board changes from the projector's render loop; update the list on the UI thread.
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            var selected = Selected;
            Notices.Clear();
            foreach (var notice in _board.Notices)
            {
                Notices.Add(notice);
            }

            Selected = selected is not null && Notices.Contains(selected) ? selected : null;
        });
    }
}
