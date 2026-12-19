using System.Globalization;
using Cantibeam.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cantibeam.App.ViewModels;

/// <summary>
/// What the stage view shows besides the lyrics: the time, how long the live item and the service have been
/// going, and a message from the operator to the musicians. The projector never shows any of it.
/// </summary>
public sealed partial class StageDisplay : ViewModelBase, IDisposable, Core.Schedules.SlideFields.ISource
{
    private readonly LiveController _live;
    private readonly Func<DateTimeOffset> _now;
    private Avalonia.Threading.DispatcherTimer? _timer;

    // When the live item went live, on this display's clock.
    private DateTimeOffset? _itemStartedAt;

    /// <summary>When the live item went live; null when nothing is live.</summary>
    public DateTimeOffset? ItemStartedAt => _itemStartedAt;

    public StageDisplay(LiveController live, Func<DateTimeOffset>? now = null)
    {
        _live = live;
        _now = now ?? (() => DateTimeOffset.Now);
        _live.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LiveController.LiveStartedAt))
            {
                _itemStartedAt = _live.LiveStartedAt is null ? null : _now();
                if (_live.LiveStartedAt is not null && ServiceStartedAt is null)
                {
                    // The service timer starts with the first item that goes live.
                    ServiceStartedAt = _now();
                }

                Tick();
            }
        };
        Tick();
    }

    /// <summary>The time of day, as hours and minutes.</summary>
    [ObservableProperty]
    public partial string Clock { get; private set; } = string.Empty;

    /// <summary>How long the live item has been on screen; empty when nothing is live.</summary>
    [ObservableProperty]
    public partial string ItemTime { get; private set; } = string.Empty;

    /// <summary>How long the service has been going, from the first item that went live; empty before that.</summary>
    [ObservableProperty]
    public partial string ServiceTime { get; private set; } = string.Empty;

    /// <summary>The operator's count-up stopwatch, m:ss; "0:00" until it is started.</summary>
    [ObservableProperty]
    public partial string Stopwatch { get; private set; } = "0:00";

    /// <summary>The stopwatch in words, for the stage menu.</summary>
    public string StopwatchText => Loc.F("Stopwatch: {0}", Stopwatch);

    /// <summary>How to show the times on the projector.</summary>
    public static string FieldsHint => Loc.F("Put {0}, {1}, {2} or {3} in the text of a slide to show that time on the projector: the clock, how long the item has been live, the service timer or the stopwatch.", Core.Schedules.SlideFields.Clock, Core.Schedules.SlideFields.Item, Core.Schedules.SlideFields.Service, Core.Schedules.SlideFields.Stopwatch);

    partial void OnStopwatchChanged(string value) => OnPropertyChanged(nameof(StopwatchText));

    /// <summary>Whether the stopwatch is counting.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStopwatch))]
    [NotifyCanExecuteChangedFor(nameof(ResetStopwatchCommand))]
    public partial bool IsStopwatchRunning { get; private set; }

    // The time on the stopwatch before it was last started, and when it was started.
    private TimeSpan _stopwatchBefore;
    private DateTimeOffset? _stopwatchSince;

    /// <summary>Whether the stopwatch is running or holds a time; the stage view only shows it then.</summary>
    public bool HasStopwatch => IsStopwatchRunning || _stopwatchBefore > TimeSpan.Zero;

    /// <summary>The time on the stopwatch now.</summary>
    public TimeSpan StopwatchElapsed => _stopwatchBefore + (_stopwatchSince is { } since ? _now() - since : TimeSpan.Zero);

    /// <summary>Starts the stopwatch, or pauses it when it runs.</summary>
    [RelayCommand]
    private void ToggleStopwatch()
    {
        if (_stopwatchSince is { } since)
        {
            _stopwatchBefore += _now() - since;
            _stopwatchSince = null;
        }
        else
        {
            _stopwatchSince = _now();
        }

        IsStopwatchRunning = _stopwatchSince is not null;
        Tick();
    }

    /// <summary>
    /// How many semitones the chords on the stage view and the phone pages are moved, -11 to 11, for when the band
    /// plays in another key than the one written; 0 shows them as written. The song itself is not changed.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TransposeText), nameof(IsTransposed))]
    [NotifyCanExecuteChangedFor(nameof(ResetTransposeCommand))]
    public partial int Transpose { get; private set; }

    public bool IsTransposed => Transpose != 0;

    /// <summary>The transposition in words, for the stage menu.</summary>
    public string TransposeText => Transpose == 0
        ? Loc.T("Chords as written")
        : Loc.F("Chords moved {0} semitones", Transpose.ToString("+0;-0", CultureInfo.CurrentCulture));

    /// <summary>A chord line moved by <see cref="Transpose"/>.</summary>
    public string TransposeChords(string line) => Transpose == 0 ? line : Core.Lyrics.ChordTransposer.TransposeLine(line, Transpose);

    /// <summary>Moves the chords a semitone up; twelve up is back to as written.</summary>
    [RelayCommand]
    private void TransposeUp() => Transpose = (Transpose + 1) % 12;

    /// <summary>Moves the chords a semitone down.</summary>
    [RelayCommand]
    private void TransposeDown() => Transpose = (Transpose - 1) % 12;

    [RelayCommand(CanExecute = nameof(IsTransposed))]
    private void ResetTranspose() => Transpose = 0;

    private bool CanResetStopwatch() => HasStopwatch;

    /// <summary>Sets the stopwatch back to 0:00; a running stopwatch keeps running from zero.</summary>
    [RelayCommand(CanExecute = nameof(CanResetStopwatch))]
    private void ResetStopwatch()
    {
        _stopwatchBefore = TimeSpan.Zero;
        _stopwatchSince = IsStopwatchRunning ? _now() : null;
        OnPropertyChanged(nameof(HasStopwatch));
        ResetStopwatchCommand.NotifyCanExecuteChanged();
        Tick();
    }

    /// <summary>Starts the stopwatch from 0:00, also when it was paused or already running.</summary>
    public void RestartStopwatch()
    {
        _stopwatchBefore = TimeSpan.Zero;
        _stopwatchSince = _now();
        IsStopwatchRunning = true;
        Tick();
    }

    /// <summary>The value of a slide placeholder (<see cref="Core.Schedules.SlideFields"/>), or null for an unknown one.</summary>
    public string? FieldValue(string field) => field switch
    {
        Core.Schedules.SlideFields.Clock => _now().ToString("HH:mm", CultureInfo.CurrentCulture),
        Core.Schedules.SlideFields.Item => Duration(_itemStartedAt is { } started ? _now() - started : TimeSpan.Zero),
        Core.Schedules.SlideFields.Service => Duration(ServiceStartedAt is { } service ? _now() - service : TimeSpan.Zero),
        Core.Schedules.SlideFields.Stopwatch => Duration(StopwatchElapsed),
        _ => null,
    };

    /// <summary>When the service timer started.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ResetServiceTimerCommand))]
    public partial DateTimeOffset? ServiceStartedAt { get; private set; }

    /// <summary>The message on the stage view now; empty for none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage), nameof(MessageNow))]
    [NotifyCanExecuteChangedFor(nameof(ClearMessageCommand))]
    public partial string Message { get; private set; } = string.Empty;

    public bool HasMessage => Message.Length > 0;

    /// <summary>The message on stage now, said for the operator.</summary>
    public string MessageNow => HasMessage ? Loc.F("On stage now: {0}", Message) : string.Empty;

    /// <summary>The message being typed, shown with <see cref="SendMessageCommand"/>.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendMessageCommand))]
    public partial string MessageDraft { get; set; } = string.Empty;

    /// <summary>Starts updating the times every second.</summary>
    public void Start()
    {
        if (_timer is null)
        {
            _timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (_, _) => Tick();
        }

        _timer.Start();
    }

    /// <summary>Updates the clock and the timers.</summary>
    public void Tick()
    {
        var now = _now();
        Clock = now.ToString("HH:mm", CultureInfo.CurrentCulture);
        ItemTime = _itemStartedAt is { } started ? Duration(now - started) : string.Empty;
        ServiceTime = ServiceStartedAt is { } service ? Duration(now - service) : string.Empty;
        Stopwatch = Duration(StopwatchElapsed);
    }

    /// <summary>A time span as m:ss, or h:mm:ss from an hour on; never negative.</summary>
    public static string Duration(TimeSpan span)
    {
        if (span < TimeSpan.Zero)
        {
            span = TimeSpan.Zero;
        }

        return span.TotalHours >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{span.Minutes}:{span.Seconds:00}");
    }

    private bool HasDraft() => !string.IsNullOrWhiteSpace(MessageDraft);

    /// <summary>Shows the typed message on the stage view.</summary>
    [RelayCommand(CanExecute = nameof(HasDraft))]
    private void SendMessage() => Message = MessageDraft.Trim();

    /// <summary>Takes the message off the stage view.</summary>
    [RelayCommand(CanExecute = nameof(HasMessage))]
    private void ClearMessage() => Message = string.Empty;

    private bool HasServiceTimer() => ServiceStartedAt is not null;

    /// <summary>Starts the service timer again from now, or from the next item that goes live when nothing is live.</summary>
    [RelayCommand(CanExecute = nameof(HasServiceTimer))]
    private void ResetServiceTimer()
    {
        ServiceStartedAt = _live.IsLive ? _now() : null;
        Tick();
    }

    /// <summary>The status of the service timer in words, for the stage menu.</summary>
    public string ServiceTimerText => ServiceStartedAt is null
        ? Loc.T("The service timer starts when the first item goes live.")
        : Loc.F("Service timer: {0}", ServiceTime);

    partial void OnServiceTimeChanged(string value) => OnPropertyChanged(nameof(ServiceTimerText));

    public void Dispose() => _timer?.Stop();
}
