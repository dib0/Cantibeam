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

    /// <summary>The section keys of the slides (V1, C, B...), each once, to jump to them; empty when there are none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSectionKeys))]
    public partial IReadOnlyList<string> SectionKeys { get; private set; } = [];

    public bool HasSectionKeys => SectionKeys.Count > 1;

    /// <summary>Goes to where the section <paramref name="key"/> next starts (see <see cref="SectionJump.Find"/>); false when there is none.</summary>
    public bool JumpTo(string key)
    {
        if (SectionJump.Find(Slides, key, SelectedIndex) is not { } index)
        {
            return false;
        }

        SelectedIndex = index;
        return true;
    }

    /// <summary>
    /// True while <see cref="Load"/> swaps the slides: the slide and theme pass through in-between states then (a
    /// slide list bound to the deck sets the selection to none while it is emptied), which must not stop and restart
    /// the playing background. <see cref="CurrentSlide"/> is announced once when it is done.
    /// </summary>
    public bool IsLoading { get; private set; }

    public void Load(ScheduleItem? item, IReadOnlyList<Slide> slides, Theme? theme, int selectedIndex = 0)
    {
        IsLoading = true;
        try
        {
            Item = item;
            Theme = theme;
            Slides.Clear();
            foreach (var slide in slides)
            {
                Slides.Add(slide);
            }

            SelectedIndex = Slides.Count == 0 ? -1 : Math.Clamp(selectedIndex, 0, Slides.Count - 1);
            SectionKeys = item is SongItem ? SectionJump.Keys(Slides) : [];
        }
        finally
        {
            IsLoading = false;
        }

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
