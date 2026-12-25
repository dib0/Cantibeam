using Cantibeam.App.Services;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Themes;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.App.ViewModels;

/// <summary>
/// What the congregation sees: the live slides, black screen, hidden text and logo, the live video or audio
/// and the theme's background video, and putting back what Clear live took off. The projector, stage and
/// NDI pictures bind to this; the main window decides what goes live.
/// </summary>
public sealed partial class LiveController : ViewModelBase, IDisposable
{
    // What was live before Clear live, so a clear by mistake can be undone.
    private (ScheduleItem Item, Slide[] Slides, Theme? Theme, int Index)? _cleared;

    public LiveController()
    {
        Playback.Restarted += (_, _) => Problem?.Invoke(Loc.T("The video player stopped responding and was started again."));
        Playback.Ended += (_, path) =>
        {
            if (Deck.Item is { } item && string.Equals(Deck.CurrentSlide?.MediaPath, path, StringComparison.Ordinal))
            {
                Finished?.Invoke(this, item);
            }
        };
        BackgroundPlayback.Restarted += (_, _) => Problem?.Invoke(Loc.T("The video player stopped responding and was started again."));
        Deck.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SlideDeckViewModel.SelectedIndex))
            {
                OnPropertyChanged(nameof(LiveStatus));
                RestartSlideshow();
                if (_removed is not null && !Deck.IsLoading)
                {
                    Avalonia.Threading.Dispatcher.UIThread.Post(DropRemoved);
                }
            }
            else if (e.PropertyName is nameof(SlideDeckViewModel.CurrentSlide) or nameof(SlideDeckViewModel.Theme) && !Deck.IsLoading)
            {
                SyncPlayback();
            }
            else if (e.PropertyName == nameof(SlideDeckViewModel.Item))
            {
                LiveStartedAt = Deck.Item is null ? null : DateTime.Now;
                if (Deck.Item is not null)
                {
                    _cleared = null;
                }

                OnPropertyChanged(nameof(IsLive));
                OnPropertyChanged(nameof(LiveStatus));
                RestartSlideshow();
            }
        };
    }

    // ---- Slideshow ----

    private Avalonia.Threading.DispatcherTimer? _slideshowTimer;
    private Avalonia.Threading.DispatcherTimer? _countdownTimer;

    /// <summary>The live item has ended by itself: its video or sound, its last timed slide, or its countdown.</summary>
    public event EventHandler<ScheduleItem>? Finished;

    // Waits for the live countdown to reach zero. One that is at zero when it goes live was put there on purpose.
    private void RestartCountdown()
    {
        _countdownTimer?.Stop();
        _countdownTimer = null;
        if (Deck.Item is not CountdownItem { ContinueWhenDone: true } countdown)
        {
            return;
        }

        var left = countdown.Spec.Remaining(LiveStartedAt, DateTime.Now);
        if (left <= TimeSpan.Zero)
        {
            return;
        }

        var timer = new Avalonia.Threading.DispatcherTimer { Interval = left };
        timer.Tick += (_, _) =>
        {
            // A timer can come a little early. More left than at the start means a time of day has passed midnight.
            var rest = countdown.Spec.Remaining(LiveStartedAt, DateTime.Now);
            if (rest > TimeSpan.Zero && rest <= left)
            {
                timer.Interval = rest;
                return;
            }

            timer.Stop();
            if (ReferenceEquals(Deck.Item, countdown))
            {
                Finished?.Invoke(this, countdown);
            }
        };
        _countdownTimer = timer;
        timer.Start();
    }

    /// <summary>How long each slide of the live slideshow shows; null when nothing live moves on by itself.</summary>
    public TimeSpan? SlideshowInterval => Deck.Item is TimedItem { IsSlideshow: true, IsReady: true } timed && (Deck.Slides.Count > 1 || timed.ContinueWhenDone)
        ? TimeSpan.FromSeconds(timed.AdvanceSeconds)
        : null;

    /// <summary>Whether the live slides are moving on by themselves now.</summary>
    public bool IsSlideshowRunning => _slideshowTimer?.IsEnabled == true;

    /// <summary>Starts the wait for the next slide again, as after each slide change; stops it when the live item is no slideshow.</summary>
    public void RestartSlideshow()
    {
        RestartCountdown();
        _slideshowTimer?.Stop();
        if (SlideshowInterval is { } interval)
        {
            if (_slideshowTimer is null)
            {
                _slideshowTimer = new Avalonia.Threading.DispatcherTimer();
                _slideshowTimer.Tick += (_, _) => AdvanceSlideshow();
            }

            _slideshowTimer.Interval = interval;
            _slideshowTimer.Start();
        }

        OnPropertyChanged(nameof(IsSlideshowRunning));
    }

    /// <summary>
    /// Shows the next slide of the live slideshow, after the last one the first again when it loops. Black, the
    /// logo and Hide content hold it where it is. Returns whether it moved; at the end of a slideshow that does not loop, it stops.
    /// </summary>
    public bool AdvanceSlideshow()
    {
        if (Deck.Item is not TimedItem { IsSlideshow: true } timed || IsPictureCovered)
        {
            return false;
        }

        if (Deck.MoveNext())
        {
            return true;
        }

        if (timed.Loop && Deck.Slides.Count > 1)
        {
            Deck.SelectedIndex = 0;
            return true;
        }

        _slideshowTimer?.Stop();
        OnPropertyChanged(nameof(IsSlideshowRunning));
        Finished?.Invoke(this, timed);
        return false;
    }

    /// <summary>Something that cannot play, said in words for the status line.</summary>
    public event Action<string>? Problem;

    /// <summary>The live slides.</summary>
    public SlideDeckViewModel Deck { get; } = new();

    public bool IsLive => Deck.Item is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LiveStatus))]
    [NotifyPropertyChangedFor(nameof(IsPictureCovered))]
    public partial bool IsBlack { get; set; }

    /// <summary>Hide content: only the theme's background shows, also instead of a picture, a presentation or a video.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LiveStatus))]
    [NotifyPropertyChangedFor(nameof(IsPictureCovered))]
    public partial bool IsTextHidden { get; set; }

    /// <summary>The theme's background (picture or video) is off: the text stays, on black.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LiveStatus))]
    public partial bool IsBackgroundHidden { get; set; }

    /// <summary>The scrolling notices are off the projector; they stay in the list and come back when turned on.</summary>
    [ObservableProperty]
    public partial bool AreNoticesHidden { get; set; }

    /// <summary>The logo is shown instead of the live content; black and logo exclude each other.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LiveStatus))]
    [NotifyPropertyChangedFor(nameof(IsPictureCovered))]
    public partial bool IsLogoShown { get; set; }

    /// <summary>When the live item went live; countdowns count from here.</summary>
    [ObservableProperty]
    public partial DateTime? LiveStartedAt { get; private set; }

    /// <summary>Plays the live video or audio.</summary>
    public MediaPlayback Playback { get; } = new();

    /// <summary>Plays the live theme's background video, silent and looping.</summary>
    public MediaPlayback BackgroundPlayback { get; } = new() { Loop = true, NoAudio = true };

    /// <summary>Whether a black screen, the logo or Hide content takes the picture's place.</summary>
    public bool IsPictureCovered => IsBlack || IsLogoShown || IsTextHidden;

    /// <summary>True while the live slide is a video or audio item: shows the playback controls.</summary>
    public bool IsLiveMedia => Deck.CurrentSlide?.MediaPath is not null;

    public string LiveStatus =>
        IsBlack ? Loc.T("Screen is black") :
        IsLogoShown ? Loc.T("Logo shown") :
        IsTextHidden ? Loc.T("Content hidden") :
        IsBackgroundHidden && Deck.Item is not null ? Loc.F("Live: {0}  ({1}/{2}), background hidden", Deck.Title, Deck.SelectedIndex + 1, Deck.Slides.Count) :
        Deck.Item is null ? Loc.T("Nothing live") :
        Loc.F("Live: {0}  ({1}/{2})", Deck.Title, Deck.SelectedIndex + 1, Deck.Slides.Count);

    /// <summary>The item that Clear live took off, while it can still be put back.</summary>
    public ScheduleItem? ClearedItem => _cleared?.Item;

    partial void OnIsBlackChanged(bool value)
    {
        if (value)
        {
            IsLogoShown = false;
        }
    }

    partial void OnIsLogoShownChanged(bool value)
    {
        if (value)
        {
            IsBlack = false;
        }
    }

    /// <summary>Tells the logo button again whether the logo shows, after it flipped itself while nothing changed.</summary>
    public void RefreshLogo() => OnPropertyChanged(nameof(IsLogoShown));

    // The live slide that was taken out of its presentation: it stays in the list until another slide is shown.
    private Slide? _removed;

    /// <summary>
    /// Replaces the live slides of the same item by slides the live one is not among. It stays on screen, at its old place
    /// between the others, and is left out once another slide is shown.
    /// </summary>
    public void ReloadAround(ScheduleItem item, IReadOnlyList<Slide> slides, Theme? theme)
    {
        if (Deck.CurrentSlide is not { } current)
        {
            return;
        }

        var place = 0;
        foreach (var before in Deck.Slides.Take(Deck.SelectedIndex))
        {
            for (var i = place; i < slides.Count; i++)
            {
                if (string.Equals(slides[i].ImagePath, before.ImagePath, StringComparison.Ordinal))
                {
                    place = i + 1;
                    break;
                }
            }
        }

        if (place == 0 && current.Number > 0)
        {
            // None of the slides before it is left: by its number in the file.
            place = slides.TakeWhile(s => s.Number > 0 && s.Number < current.Number).Count();
        }

        Reload(item, [.. slides.Take(place), current, .. slides.Skip(place)], theme, place);
        _removed = current;
    }

    private void DropRemoved()
    {
        if (_removed is not { } removed || Deck.Item is not { } item || Deck.CurrentSlide is not { } current || ReferenceEquals(current, removed))
        {
            return;
        }

        var slides = Deck.Slides.Where(s => !ReferenceEquals(s, removed)).ToList();
        Reload(item, slides, Deck.Theme, slides.FindIndex(s => ReferenceEquals(s, current)));
    }

    /// <summary>Puts slides live, out of black and logo unless <paramref name="keepScreen"/>.</summary>
    public void Show(ScheduleItem item, IReadOnlyList<Slide> slides, Theme? theme, int index, bool keepScreen = false)
    {
        _removed = null;
        Deck.Load(item, [.. slides], theme, index);
        if (!keepScreen)
        {
            IsBlack = false;
            IsLogoShown = false;
        }

        OnPropertyChanged(nameof(LiveStatus));
        RestartSlideshow();
    }

    /// <summary>Replaces the live slides of the same item, as when its pages finish rendering, without changing black or logo.</summary>
    public void Reload(ScheduleItem item, IReadOnlyList<Slide> slides, Theme? theme, int index)
    {
        _removed = null;
        Deck.Load(item, [.. slides], theme, index);
        OnPropertyChanged(nameof(LiveStatus));
        RestartSlideshow();
    }

    /// <summary>Takes everything off; with <paramref name="remember"/>, so Undo can put it back.</summary>
    public void Clear(bool remember)
    {
        _cleared = remember && Deck.Item is { } item ? (item, Deck.Slides.ToArray(), Deck.Theme, Deck.SelectedIndex) : null;
        Deck.Clear();
        OnPropertyChanged(nameof(LiveStatus));
    }

    /// <summary>Whether Undo can put back what was cleared: nothing else went live, and the item is still in the schedule.</summary>
    public bool CanUndoClear(ICollection<ScheduleItem> schedule) => _cleared is { } cleared && Deck.Item is null && schedule.Contains(cleared.Item);

    public bool UndoClear(ICollection<ScheduleItem> schedule)
    {
        if (!CanUndoClear(schedule) || _cleared is not { } cleared)
        {
            return false;
        }

        _cleared = null;
        Deck.Load(cleared.Item, cleared.Slides, cleared.Theme, cleared.Index);
        OnPropertyChanged(nameof(LiveStatus));
        return true;
    }

    /// <summary>Starts, switches or stops playback to match the live slide.</summary>
    private void SyncPlayback()
    {
        // The theme's video background plays behind text slides; pictures and videos cover it.
        // A camera background plays the same way.
        if (Deck.Theme?.BackgroundSource is { } background
            && Deck.CurrentSlide is { ImagePath: null, VideoPath: null })
        {
            BackgroundPlayback.Play(background);
            if (BackgroundPlayback.UnavailableReason is { } problem)
            {
                Problem?.Invoke(problem);
            }
        }
        else
        {
            BackgroundPlayback.Stop();
        }

        if (Deck.CurrentSlide?.MediaPath is { } path)
        {
            Playback.Play(path);
            if (Playback.UnavailableReason is { } reason)
            {
                Problem?.Invoke(reason);
            }
        }
        else
        {
            Playback.Stop();
        }

        OnPropertyChanged(nameof(IsLiveMedia));
    }

    public void Dispose()
    {
        _slideshowTimer?.Stop();
        _countdownTimer?.Stop();
        Playback.Dispose();
        BackgroundPlayback.Dispose();
    }
}
