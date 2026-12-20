using Cantibeam.Core.Schedules;
using CommunityToolkit.Mvvm.Input;

namespace Cantibeam.App.ViewModels;

// One presentation in several places of the schedule: copies of an item, and parts of its slides as items of their own.
public sealed partial class MainWindowViewModel
{
    /// <summary>Puts a copy of the selected item after it, to use it again elsewhere in the schedule.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void CopyItem()
    {
        if (SelectedScheduleItem is { } item && ScheduleItemTypes.Copy(item) is { } copy)
        {
            AddItem(copy);
        }
    }

    /// <summary>Whether the preview shows the slides of a presentation, which can be copied and split off.</summary>
    public bool IsPresentationPreviewed => Preview.Item is PresentationItem { IsReady: true } && Preview.CurrentSlide is { Number: > 0 };

    private bool CanSplitPresentation() => IsPresentationPreviewed && Preview.Item is PresentationItem item && item.SlidesShown is [var first, _, ..] && Preview.CurrentSlide!.Number != first;

    private bool CanCopySlide() => IsPresentationPreviewed;

    /// <summary>Puts the slide chosen in the preview in the schedule as an item of its own, after the presentation; that one keeps it too.</summary>
    [RelayCommand(CanExecute = nameof(CanCopySlide))]
    private void CopySlide()
    {
        if (Preview.Item is PresentationItem item && Preview.CurrentSlide is { Number: > 0 } slide && Part(item, [slide.Number]) is { } part)
        {
            AddItem(part);
        }
    }

    /// <summary>The slide chosen in the preview and those after it become an item of their own, which can be moved to another place.</summary>
    [RelayCommand(CanExecute = nameof(CanSplitPresentation))]
    private void SplitPresentation()
    {
        if (!CanSplitPresentation() || Preview.Item is not PresentationItem item)
        {
            return;
        }

        var shown = item.SlidesShown;
        var at = shown.ToList().IndexOf(Preview.CurrentSlide!.Number);
        if (at <= 0 || Part(item, [.. shown.Skip(at)]) is not { } rest)
        {
            return;
        }

        // When one of the slides that go is live, it stays on screen as a part of the new item.
        if (ReferenceEquals(Live.Item, item) && Live.CurrentSlide is { ImagePath: { } picture, Number: var live } && rest.SlidesShown.Contains(live))
        {
            var slides = rest.BuildSlides(SlideOptions());
            LiveControl.Reload(rest, slides, ThemeFor(rest), Math.Max(0, IndexOfPicture(slides, picture)));
        }

        var before = item.SlideNumbers;
        var after = SlideSelection.Format([.. shown.Take(at)]);
        Document.Edit(item, () => item.SlideNumbers = before, () => item.SlideNumbers = after, rest);
        SelectedScheduleItem = rest;
    }

    /// <summary>
    /// After Undo or Redo of a split, the live slide can belong to the other part, and the part that was live can be gone:
    /// the slide stays on screen and goes on with the part that has it now.
    /// </summary>
    private void FollowLivePicture()
    {
        if (Live.Item is not PresentationItem live || Live.CurrentSlide?.ImagePath is not { } picture
            || (ScheduleItems.Contains(live) && IndexOfPicture(live.BuildSlides(SlideOptions()), picture) >= 0))
        {
            return;
        }

        foreach (var part in ScheduleItems.OfType<PresentationItem>().Where(p => p != live && string.Equals(p.Path, live.Path, StringComparison.Ordinal)))
        {
            var slides = part.BuildSlides(SlideOptions());
            if (IndexOfPicture(slides, picture) is var index and >= 0)
            {
                LiveControl.Reload(part, slides, ThemeFor(part), index);
                return;
            }
        }
    }

    /// <summary>A copy of a presentation with some of its slides. What happens when it goes live stays with the first part.</summary>
    private static PresentationItem? Part(PresentationItem item, IReadOnlyList<int> slides)
    {
        if (ScheduleItemTypes.Copy(item) is not PresentationItem part)
        {
            return null;
        }

        part.Actions = [];
        part.SlideNumbers = SlideSelection.Format(slides);
        part.Notes = item.Notes;
        part.Pages = item.Pages;
        return part;
    }

    private static int IndexOfPicture(IReadOnlyList<Slide> slides, string picture)
    {
        for (var i = 0; i < slides.Count; i++)
        {
            if (string.Equals(slides[i].ImagePath, picture, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }
}
