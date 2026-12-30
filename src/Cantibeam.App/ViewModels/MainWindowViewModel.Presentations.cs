using Cantibeam.App.Services;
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
        if (SlideItem(Preview.CurrentSlide) is { } part)
        {
            AddItem(part);
        }
    }

    /// <summary>
    /// A new item that shows only <paramref name="slide"/> of the presentation in the preview, to put somewhere in the
    /// schedule (a slide dragged there); null when the preview shows something else.
    /// </summary>
    public ScheduleItem? SlideItem(Slide? slide) =>
        Preview.Item is PresentationItem { IsReady: true } item && slide is { Number: > 0 } ? Part(item, [slide.Number]) : null;

    private bool CanRenameItem() => SelectedScheduleItem is INamedItem;

    /// <summary>
    /// Gives the selected item another name in the schedule, such as “Sermon” for a presentation that shows its file
    /// name. An item named after its file gets that name back with an empty one; other items keep the name they had.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRenameItem))]
    private async Task RenameItemAsync()
    {
        if (SelectedScheduleItem is not { } item || item is not INamedItem named)
        {
            return;
        }

        var ofFile = item is ImageItem or VideoItem or AudioItem or PresentationItem;
        var before = named.Name;
        var answer = await _dialogs.AskNameAsync(Loc.T("Rename"), Loc.T("Name in the schedule"), before, ofFile ? Loc.T("Leave the name empty to show the name of the file again.") : null);
        if (answer?.Trim() is not { } after || (after.Length == 0 && !ofFile) || string.Equals(after, before, StringComparison.Ordinal))
        {
            return;
        }

        Document.Edit(item, () => named.Name = before, () => named.Name = after);
    }

    /// <summary>Whether the selected item is a presentation, which can be kept as a standard presentation.</summary>
    public bool IsPresentationSelected => SelectedScheduleItem is PresentationItem;

    /// <summary>
    /// Keeps the file of the selected presentation as a standard presentation: a copy in the folder "presentations"
    /// of the media library, where the Media tab lists it for later services and a portal shares it with the other
    /// computers. A standard presentation of the same name is replaced, after asking: the way to bring one up to date.
    /// </summary>
    [RelayCommand(CanExecute = nameof(IsPresentationSelected))]
    private async Task SaveAsStandardPresentationAsync()
    {
        if (SelectedScheduleItem is not PresentationItem item)
        {
            return;
        }

        var name = item.FileName;
        var folder = _services.Paths.PresentationsDirectory;
        var target = System.IO.Path.Combine(folder, name);
        if (!Cantibeam.Sync.Contracts.LibraryPath.IsValidFileName(name) || !File.Exists(item.Path))
        {
            StatusText = Loc.F("“{0}” cannot be kept as a standard presentation: its file is missing, or its name cannot be used.", name);
            return;
        }

        if (string.Equals(System.IO.Path.GetFullPath(item.Path), System.IO.Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
        {
            StatusText = Loc.F("“{0}” is a standard presentation already.", name);
            return;
        }

        if (File.Exists(target)
            && !await _dialogs.ConfirmAsync(Loc.T("Standard presentation"), Loc.F("There is a standard presentation “{0}” already. Replace it with this one?", name), Loc.T("Replace")))
        {
            return;
        }

        try
        {
            await Task.Run(() =>
            {
                Directory.CreateDirectory(folder);
                File.Copy(item.Path, target, overwrite: true);
                // Changed now, whatever the age of the file it came from: a sync takes this one over the portal's.
                File.SetLastWriteTimeUtc(target, DateTime.UtcNow);
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = Loc.F("“{0}” could not be kept as a standard presentation: {1}", name, ex.Message);
            return;
        }

        await RefreshMediaAsync();
        StatusText = Loc.F("“{0}” is a standard presentation now: find it on the Media tab, in the folder presentations.", name);
    }

    private bool CanRenameSlide() => IsPresentationPreviewed && ScheduleItems.Contains(Preview.Item!);

    /// <summary>
    /// Gives the slide chosen in the preview a name, such as “Welcome” in place of “Slide 1”; the lists of the preview
    /// and of what is live show it. An empty name gives the slide its number back.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRenameSlide))]
    private async Task RenameSlideAsync()
    {
        if (!CanRenameSlide() || Preview.Item is not PresentationItem item || Preview.CurrentSlide is not { Number: var slide })
        {
            return;
        }

        var answer = await _dialogs.AskNameAsync(Loc.T("Rename slide"), Loc.T("Name of the slide"), item.SlideName(slide), Loc.T("Leave the name empty to show the number of the slide again."));
        if (answer is null)
        {
            return;
        }

        var before = item.SlideNames;
        var after = item.WithSlideName(slide, answer);
        if (string.Equals(after.GetValueOrDefault(slide), before.GetValueOrDefault(slide), StringComparison.Ordinal))
        {
            return;
        }

        Document.Edit(item, () => item.SlideNames = before, () => item.SlideNames = after);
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

    /// <summary>
    /// A copy of a presentation with some of its slides. What happens when it goes live stays with the first part, and
    /// so does a name the user gave it: the part says which slides of the file it shows.
    /// </summary>
    private static PresentationItem? Part(PresentationItem item, IReadOnlyList<int> slides)
    {
        if (ScheduleItemTypes.Copy(item) is not PresentationItem part)
        {
            return null;
        }

        part.Actions = [];
        part.Name = string.Empty;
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
