using Cantibeam.App.Services;
using Cantibeam.Core.Schedules;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.App.ViewModels;

/// <summary>
/// Whether an item is a timed slideshow that starts again, with its name: the editor of a group of pictures or a
/// presentation, and a part of the announcement editor.
/// </summary>
public sealed partial class SlideshowViewModel : ViewModelBase
{
    private readonly bool _slides;

    /// <param name="title">The name in the schedule.</param>
    /// <param name="seconds">Seconds per picture or slide; 0 waits for Next.</param>
    /// <param name="loop">Whether it starts again after the last one.</param>
    /// <param name="slides">For a presentation or announcement: speaks of slides instead of pictures.</param>
    public SlideshowViewModel(string title, int seconds, bool loop, bool slides = false)
    {
        _slides = slides;
        Title = title;
        IsTimed = seconds > 0;
        Seconds = seconds > 0 ? seconds : 8;
        Loop = loop;
    }

    [ObservableProperty]
    public partial string Title { get; set; }

    /// <summary>A group of pictures has a name of its own; a presentation is named after its file.</summary>
    public bool CanRename => !_slides;

    public string WindowTitle => _slides ? Loc.T("Presentation") : Loc.T("Pictures");

    public string NextLabel => _slides ? Loc.T("Next slide after") : Loc.T("Next picture after");

    public string SecondsLabel => _slides ? Loc.T("Seconds per slide") : Loc.T("Seconds per picture");

    public string LoopLabel => _slides ? Loc.T("Start again after the last slide") : Loc.T("Start again after the last picture");

    /// <summary>Whether the pictures or slides move on by themselves.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    public partial bool IsTimed { get; set; }

    /// <summary>How long each picture or slide shows, while <see cref="IsTimed"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    public partial decimal? SecondsValue { get; set; }

    /// <summary>After the last one, start again from the first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    public partial bool Loop { get; set; }

    /// <summary>The seconds to store: 0 when they wait for Next.</summary>
    public int Seconds
    {
        get => IsTimed ? (int)Math.Clamp(SecondsValue ?? 0, 1, TimedItem.MaxAdvanceSeconds) : 0;
        set => SecondsValue = value;
    }

    /// <summary>What will happen, in words.</summary>
    public string Summary =>
        _slides
            ? !IsTimed ? Loc.T("The slides wait for Next, as usual.")
            : Loop ? Loc.F("Each slide shows for {0} seconds; after the last one the first comes again, until something else goes live.", Seconds)
            : Loc.F("Each slide shows for {0} seconds; the last one stays.", Seconds)
        : !IsTimed ? Loc.T("The pictures wait for Next, as usual.")
        : Loop ? Loc.F("Each picture shows for {0} seconds; after the last one the first comes again, until something else goes live.", Seconds)
        : Loc.F("Each picture shows for {0} seconds; the last one stays.", Seconds);
}
