using Cantibeam.App.Services;
using Cantibeam.Core.Schedules;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.App.ViewModels;

/// <summary>A slide of a presentation to choose, with a small picture once it is loaded.</summary>
public sealed partial class SlideChoice(int number, string picturePath) : ObservableObject
{
    public int Number => number;

    public string PicturePath => picturePath;

    public string Label => Loc.F("Slide {0}", number);

    [ObservableProperty] public partial bool IsChosen { get; set; }

    [ObservableProperty] public partial Avalonia.Media.Imaging.Bitmap? Picture { get; set; }
}

/// <summary>
/// Whether an item is a timed slideshow that starts again, with its name: the editor of a group of pictures or a
/// presentation, and a part of the announcement editor.
/// </summary>
public sealed partial class SlideshowViewModel : ViewModelBase, IDisposable
{
    private readonly bool _slides;

    /// <param name="title">The name in the schedule.</param>
    /// <param name="seconds">Seconds per picture or slide; 0 waits for Next.</param>
    /// <param name="loop">Whether it starts again after the last one.</param>
    /// <param name="slides">For a presentation or announcement: speaks of slides instead of pictures.</param>
    /// <param name="presentation">The presentation whose slides can be chosen.</param>
    public SlideshowViewModel(string title, int seconds, bool loop, bool slides = false, PresentationItem? presentation = null)
    {
        CanChooseSlides = presentation is not null;
        if (presentation is not null)
        {
            // Of a slide in steps, the last one shows everything.
            var pictures = new PresentationItem(presentation.Path) { Pages = presentation.Pages }.BuildSlides(new SlideOptions()).Where(s => s.Number > 0);
            SlideChoices = [.. pictures.GroupBy(s => s.Number).Select(g => new SlideChoice(g.Key, g.Last().ImagePath!))];
            SlidesText = presentation.SlideNumbers ?? string.Empty;
            MatchChoices(SlidesText);
            foreach (var choice in SlideChoices)
            {
                choice.PropertyChanged += OnChoiceChanged;
            }
        }

        _slides = slides;
        Title = title;
        IsTimed = seconds > 0;
        Seconds = seconds > 0 ? seconds : 8;
        Loop = loop;
    }

    [ObservableProperty]
    public partial string Title { get; set; }

    // ---- Which slides ----

    public bool CanChooseSlides { get; }

    /// <summary>The slides to choose from; empty while the presentation is still being prepared.</summary>
    public IReadOnlyList<SlideChoice> SlideChoices { get; } = [];

    public bool HasSlideChoices => SlideChoices.Count > 0;

    /// <summary>The chosen slides as text, such as "1-3, 5"; empty for all of them. The check marks follow it, and it follows them.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SlidesProblem), nameof(HasSlidesProblem), nameof(IsValid))]
    public partial string SlidesText { get; set; } = string.Empty;

    private bool _noneChosen;
    private bool _matching;

    /// <summary>The choice to store; null for every slide.</summary>
    public string? ChosenSlides =>
        SlideSelection.Parse(SlidesText) is { } chosen && !chosen.SequenceEqual(SlideChoices.Select(c => c.Number)) ? SlideSelection.Format(chosen) : null;

    public string? SlidesProblem =>
        _noneChosen ? Loc.T("Choose at least one slide.")
        : !string.IsNullOrWhiteSpace(SlidesText) && SlideSelection.Parse(SlidesText) is null ? Loc.T("Write slide numbers, such as 1-3, 5.")
        : HasSlideChoices && SlideSelection.Parse(SlidesText) is { } chosen && !chosen.Any(n => SlideChoices.Any(c => c.Number == n)) ? Loc.T("The file has none of the chosen slides.")
        : null;

    public bool HasSlidesProblem => SlidesProblem is not null;

    /// <summary>Whether OK can be pressed.</summary>
    public bool IsValid => !HasSlidesProblem;

    partial void OnSlidesTextChanged(string value)
    {
        if (_matching)
        {
            return;
        }

        _noneChosen = false;
        MatchChoices(value);
    }

    private void MatchChoices(string value)
    {
        _matching = true;
        var chosen = SlideSelection.Parse(value);
        var all = string.IsNullOrWhiteSpace(value);
        foreach (var choice in SlideChoices)
        {
            choice.IsChosen = all || chosen?.Contains(choice.Number) == true;
        }

        _matching = false;
    }

    private void OnChoiceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_matching || e.PropertyName != nameof(SlideChoice.IsChosen) || sender is not SlideChoice changed)
        {
            return;
        }

        // An order written by hand stays; a slide added goes in its place in the file when the rest is in that order.
        var chosen = (SlideSelection.Parse(SlidesText) ?? [.. SlideChoices.Where(c => c.IsChosen || c == changed).Select(c => c.Number)]).ToList();
        var ordered = chosen.SequenceEqual(chosen.Order());
        chosen.Remove(changed.Number);
        if (changed.IsChosen)
        {
            chosen.Add(changed.Number);
        }

        Choose(ordered ? [.. chosen.Order()] : chosen);
    }

    private void Choose(List<int> slides)
    {
        _matching = true;
        _noneChosen = slides.Count == 0;
        SlidesText = slides.SequenceEqual(SlideChoices.Select(c => c.Number)) ? string.Empty : SlideSelection.Format(slides);
        _matching = false;
        OnPropertyChanged(nameof(SlidesProblem));
        OnPropertyChanged(nameof(HasSlidesProblem));
        OnPropertyChanged(nameof(IsValid));
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void AllSlides()
    {
        SlidesText = " "; // Also when the text is empty because nothing was chosen.
        SlidesText = string.Empty;
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void NoSlides()
    {
        _matching = true;
        foreach (var choice in SlideChoices)
        {
            choice.IsChosen = false;
        }

        _matching = false;
        Choose([]);
    }

    private readonly CancellationTokenSource _closed = new();

    /// <summary>Loads the small pictures one by one, so the window opens at once for a long presentation too.</summary>
    public async Task LoadPicturesAsync()
    {
        var closed = _closed.Token;
        foreach (var choice in SlideChoices)
        {
            try
            {
                var picture = await Task.Run(() =>
                {
                    using var stream = File.OpenRead(choice.PicturePath);
                    return Avalonia.Media.Imaging.Bitmap.DecodeToWidth(stream, 320);
                }, closed);
                if (closed.IsCancellationRequested)
                {
                    picture.Dispose();
                    return;
                }

                choice.Picture = picture;
            }
            catch (OperationCanceledException)
            {
                return; // The window is closed.
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
            {
                // The number under it says which slide it is.
            }
        }
    }

    public void Dispose()
    {
        _closed.Cancel();
        _closed.Dispose();
        foreach (var choice in SlideChoices)
        {
            var picture = choice.Picture;
            choice.Picture = null;
            picture?.Dispose();
        }
    }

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
