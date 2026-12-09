using Cantibeam.App.Services;
using Cantibeam.Core.Schedules;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.App.ViewModels;

/// <summary>The editor of a group of pictures: its name, and whether it is a timed slideshow that starts again.</summary>
public sealed partial class SlideshowViewModel : ViewModelBase
{
    public SlideshowViewModel(string title, int seconds, bool loop)
    {
        Title = title;
        IsTimed = seconds > 0;
        Seconds = seconds > 0 ? seconds : 8;
        Loop = loop;
    }

    [ObservableProperty]
    public partial string Title { get; set; }

    /// <summary>Whether the pictures move on by themselves.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    public partial bool IsTimed { get; set; }

    /// <summary>How long each picture shows, while <see cref="IsTimed"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    public partial decimal? SecondsValue { get; set; }

    /// <summary>After the last picture, start again from the first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    public partial bool Loop { get; set; }

    /// <summary>The seconds to store: 0 when the pictures wait for Next.</summary>
    public int Seconds
    {
        get => IsTimed ? (int)Math.Clamp(SecondsValue ?? 0, 1, ImageGroupItem.MaxAdvanceSeconds) : 0;
        set => SecondsValue = value;
    }

    /// <summary>What will happen, in words.</summary>
    public string Summary =>
        !IsTimed ? Loc.T("The pictures wait for Next, as usual.")
        : Loop ? Loc.F("Each picture shows for {0} seconds; after the last one the first comes again, until something else goes live.", Seconds)
        : Loc.F("Each picture shows for {0} seconds; the last one stays.", Seconds);
}
