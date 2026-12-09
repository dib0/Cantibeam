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
        Deck.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SlideDeckViewModel.SelectedIndex))
            {
                OnPropertyChanged(nameof(LiveStatus));
            }
            else if (e.PropertyName is nameof(SlideDeckViewModel.CurrentSlide) or nameof(SlideDeckViewModel.Theme))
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
            }
        };
    }

    /// <summary>Something that cannot play, said in words for the status line.</summary>
    public event Action<string>? Problem;

    /// <summary>The live slides.</summary>
    public SlideDeckViewModel Deck { get; } = new();

    public bool IsLive => Deck.Item is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LiveStatus))]
    public partial bool IsBlack { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LiveStatus))]
    public partial bool IsTextHidden { get; set; }

    /// <summary>The logo is shown instead of the live content; black and logo exclude each other.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LiveStatus))]
    public partial bool IsLogoShown { get; set; }

    /// <summary>When the live item went live; countdowns count from here.</summary>
    [ObservableProperty]
    public partial DateTime? LiveStartedAt { get; private set; }

    /// <summary>Plays the live video or audio.</summary>
    public MediaPlayback Playback { get; } = new();

    /// <summary>Plays the live theme's background video, silent and looping.</summary>
    public MediaPlayback BackgroundPlayback { get; } = new() { Loop = true, NoAudio = true };

    /// <summary>True while the live slide is a video or audio item: shows the playback controls.</summary>
    public bool IsLiveMedia => Deck.CurrentSlide?.MediaPath is not null;

    public string LiveStatus =>
        IsBlack ? Loc.T("Screen is black") :
        IsLogoShown ? Loc.T("Logo shown") :
        IsTextHidden ? Loc.T("Text hidden") :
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

    /// <summary>Puts slides live, out of black and logo.</summary>
    public void Show(ScheduleItem item, IReadOnlyList<Slide> slides, Theme? theme, int index)
    {
        Deck.Load(item, [.. slides], theme, index);
        IsBlack = false;
        IsLogoShown = false;
        OnPropertyChanged(nameof(LiveStatus));
    }

    /// <summary>Replaces the live slides of the same item, as when its pages finish rendering, without changing black or logo.</summary>
    public void Reload(ScheduleItem item, IReadOnlyList<Slide> slides, Theme? theme, int index)
    {
        Deck.Load(item, [.. slides], theme, index);
        OnPropertyChanged(nameof(LiveStatus));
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
        if (Deck.Theme is { BackgroundKind: BackgroundKind.Video, BackgroundPath: { } background }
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
        Playback.Dispose();
        BackgroundPlayback.Dispose();
    }
}
