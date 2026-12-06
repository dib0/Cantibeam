using System.Collections.ObjectModel;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Themes;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.App.ViewModels;

/// <summary>The slides of one schedule item, with a selection. Used for both preview and live.</summary>
public sealed partial class SlideDeckViewModel : ViewModelBase
{
    public ObservableCollection<Slide> Slides { get; } = [];

    [ObservableProperty]
    public partial ScheduleItem? Item { get; private set; }

    [ObservableProperty]
    public partial Theme? Theme { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentSlide), nameof(NextSlide))]
    public partial int SelectedIndex { get; set; } = -1;

    public Slide? CurrentSlide => SelectedIndex >= 0 && SelectedIndex < Slides.Count ? Slides[SelectedIndex] : null;

    public Slide? NextSlide => SelectedIndex + 1 >= 0 && SelectedIndex + 1 < Slides.Count ? Slides[SelectedIndex + 1] : null;

    public string Title => Item?.Title ?? string.Empty;

    public void Load(ScheduleItem? item, IReadOnlyList<Slide> slides, Theme? theme, int selectedIndex = 0)
    {
        Item = item;
        Theme = theme;
        Slides.Clear();
        foreach (var slide in slides)
        {
            Slides.Add(slide);
        }

        SelectedIndex = Slides.Count == 0 ? -1 : Math.Clamp(selectedIndex, 0, Slides.Count - 1);
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(CurrentSlide));
        OnPropertyChanged(nameof(NextSlide));
    }

    public void Clear() => Load(null, [], null, -1);

    public bool MoveNext()
    {
        if (SelectedIndex + 1 < Slides.Count)
        {
            SelectedIndex++;
            return true;
        }

        return false;
    }

    public bool MovePrevious()
    {
        if (SelectedIndex > 0)
        {
            SelectedIndex--;
            return true;
        }

        return false;
    }
}
