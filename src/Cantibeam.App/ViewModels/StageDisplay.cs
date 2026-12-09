using System.Globalization;
using Cantibeam.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cantibeam.App.ViewModels;

/// <summary>
/// What the stage view shows besides the lyrics: the time, how long the live item and the service have been
/// going, and a message from the operator to the musicians. The projector never shows any of it.
/// </summary>
public sealed partial class StageDisplay : ViewModelBase, IDisposable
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
