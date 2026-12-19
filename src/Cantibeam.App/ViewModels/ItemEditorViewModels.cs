using Cantibeam.App.Services;
using System.Collections.ObjectModel;
using Cantibeam.Core.Schedules;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cantibeam.App.ViewModels;

/// <summary>
/// Edits an announcement: a title for the schedule and free text (blank lines separate slides), and
/// optionally a picture or video shown behind the text instead of the theme's background.
/// </summary>
public sealed partial class AnnouncementViewModel : ViewModelBase
{
    public AnnouncementViewModel(string title, string text, string? backgroundPath = null, string? backgroundName = null)
    {
        Title = title;
        Text = text;
        BackgroundPath = string.IsNullOrEmpty(backgroundPath) ? null : backgroundPath;
        BackgroundName = BackgroundPath is null ? null : string.IsNullOrWhiteSpace(backgroundName) ? Path.GetFileName(BackgroundPath) : backgroundName;
    }

    /// <summary>Asks for a file (title, filter); null when cancelled. Without it the background cannot be chosen.</summary>
    public Func<string, FileFilter, Task<string?>>? OpenFile { get; init; }

    [ObservableProperty] public partial string Title { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsValid))]
    public partial string Text { get; set; }

    /// <summary>A title line above the text on every slide.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsValid))]
    public partial string Heading { get; set; } = string.Empty;

    /// <summary>A web address shown as a QR code on every slide.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsValid), nameof(HasLink))]
    public partial string Link { get; set; } = string.Empty;

    /// <summary>Whether the slides move on by themselves and start again.</summary>
    public SlideshowViewModel Timing { get; init; } = new(string.Empty, 0, loop: false, slides: true);

    public bool HasLink => !string.IsNullOrWhiteSpace(Link);

    /// <summary>Ready-made texts for the votum and greeting, the collection and the blessing.</summary>
    public IReadOnlyList<ReadyText> ReadyTexts { get; } = Core.Schedules.ReadyTexts.All(Loc.T);

    /// <summary>Choosing a ready-made text fills in the name and the text; they can still be changed.</summary>
    [ObservableProperty]
    public partial ReadyText? SelectedReadyText { get; set; }

    partial void OnSelectedReadyTextChanged(ReadyText? value)
    {
        if (value is not null)
        {
            Title = value.Name;
            Text = value.Text;
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBackground), nameof(BackgroundDescription))]
    public partial string? BackgroundPath { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BackgroundDescription))]
    public partial string? BackgroundName { get; private set; }

    public bool HasBackground => BackgroundPath is not null;

    public string BackgroundDescription => BackgroundPath is null ? Loc.T("The theme's background")
        : TextItem.IsVideo(BackgroundPath) ? Loc.F("Video: {0}", BackgroundName)
        : Loc.F("Image: {0}", BackgroundName);

    /// <summary>Text, a title or a QR code: an announcement needs at least one of them.</summary>
    public bool IsValid => !string.IsNullOrWhiteSpace(Text) || !string.IsNullOrWhiteSpace(Heading) || HasLink;

    [RelayCommand]
    private Task ChooseBackgroundPictureAsync() =>
        ChooseBackgroundAsync(Loc.T("Background image"), new FileFilter(Loc.T("Images"), "*.png", "*.jpg", "*.jpeg", "*.bmp", "*.webp"));

    [RelayCommand]
    private Task ChooseBackgroundVideoAsync() =>
        ChooseBackgroundAsync(Loc.T("Background video"), new FileFilter(Loc.T("Videos"), "*.mp4", "*.m4v", "*.mov", "*.mkv", "*.webm", "*.avi", "*.wmv", "*.mpg", "*.mpeg"));

    [RelayCommand]
    private void RemoveBackground()
    {
        BackgroundPath = null;
        BackgroundName = null;
    }

    private async Task ChooseBackgroundAsync(string title, FileFilter filter)
    {
        if (OpenFile is not null && await OpenFile(title, filter) is { Length: > 0 } path)
        {
            BackgroundPath = path;
            BackgroundName = Path.GetFileName(path);
        }
    }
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

/// <summary>Edits the name and address of a web page or stream.</summary>
public sealed partial class WebItemViewModel(string title, string address) : ViewModelBase
{
    [ObservableProperty] public partial string Title { get; set; } = title;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsValid))]
    [NotifyPropertyChangedFor(nameof(Hint))]
    public partial string Address { get; set; } = address;

    public string? CleanAddress => WebItem.Clean(Address);

    public bool IsValid => CleanAddress is not null;

    /// <summary>How the address will be shown.</summary>
    public string Hint => CleanAddress is not { } clean ? Loc.T("Type a web address, such as https://www.youtube.com/watch?v=... or rtsp://192.168.1.30/stream.")
        : WebItem.IsStream(clean) ? Loc.T("A stream: it plays like a video, on every output.")
        : Loc.T("A web page: it shows on the projector only, not on output 2, the stage view or NDI.");

    public string ResolvedTitle => !string.IsNullOrWhiteSpace(Title) ? Title.Trim()
        : CleanAddress is { } clean ? new Uri(clean).Host
        : string.Empty;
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
