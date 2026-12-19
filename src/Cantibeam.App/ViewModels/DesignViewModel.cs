using System.Collections.ObjectModel;
using Avalonia.Media;
using Cantibeam.App.Services;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Themes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cantibeam.App.ViewModels;

/// <summary>
/// The editor of slides of your own. The pages are never changed in place: every change makes new ones, so undo
/// and redo only have to go back to the earlier pages.
/// </summary>
public sealed partial class DesignViewModel : ViewModelBase
{
    private const int MaxUndo = 200;
    private readonly List<(IReadOnlyList<DesignPage> Pages, int Page)> _undo = [];
    private readonly List<(IReadOnlyList<DesignPage> Pages, int Page)> _redo = [];
    private string? _lastChange;

    public DesignViewModel(string title, IReadOnlyList<DesignPage> pages, Theme theme, int seconds = 0, bool loop = false)
    {
        Title = title;
        Theme = theme;
        Pages = pages.Count > 0 ? pages : [new DesignPage([])];
        Timing = new SlideshowViewModel(title, seconds, loop, slides: true);
        ShowThumbnails();
    }

    [ObservableProperty] public partial string Title { get; set; }

    public string ResolvedTitle => string.IsNullOrWhiteSpace(Title) ? Loc.T("Own slides") : Title.Trim();

    /// <summary>The theme the slides show with: its background and font.</summary>
    public Theme Theme { get; }

    /// <summary>Whether the slides move on by themselves.</summary>
    public SlideshowViewModel Timing { get; }

    /// <summary>Asks for a picture file; set by the dialog.</summary>
    public Func<Task<string?>> PickPicture { get; init; } = static () => Task.FromResult<string?>(null);

    /// <summary>The fonts to choose from; the first is the theme's.</summary>
    public IReadOnlyList<string> Fonts { get; } = [Loc.T("Font of the theme"), .. ThemesViewModel.SystemFonts()];

    public IReadOnlyList<TextAlign> Alignments { get; } = [TextAlign.Left, TextAlign.Center, TextAlign.Right];

    /// <summary>The slides as they are now.</summary>
    public IReadOnlyList<DesignPage> Pages { get; private set; }

    /// <summary>The slides in the list at the side.</summary>
    public ObservableCollection<Slide> Thumbnails { get; } = [];

    [ObservableProperty]
    public partial int PageIndex { get; set; }

    /// <summary>Which element is selected; -1 for none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Selected))]
    public partial int ElementIndex { get; set; } = -1;

    public DesignPage Page => Pages[Math.Clamp(PageIndex, 0, Pages.Count - 1)];

    public Slide CurrentSlide => new() { Design = Page, Lines = Page.Lines, IsProse = true };

    public DesignElement? Selected => ElementIndex >= 0 && ElementIndex < Page.Elements.Count ? Page.Elements[ElementIndex] : null;

    public bool HasSelection => Selected is not null;

    public bool IsText => Selected?.Kind == DesignKind.Text;

    /// <summary>Whether the selected element has a colour inside.</summary>
    public bool HasFill => Selected is { Kind: not (DesignKind.Line or DesignKind.Picture) };

    public bool HasLine => Selected is { Kind: not DesignKind.Text };

    // ---- The selected element ----

    public string Text { get => Selected?.Text ?? string.Empty; set => Change("text", e => e with { Text = value ?? string.Empty }); }

    public string? FontFamily
    {
        get => Selected?.FontFamily is { Length: > 0 } font ? font : Fonts[0];
        set
        {
            // The list says null for a font this computer does not have: the slide keeps it.
            if (value is not null)
            {
                Change("font", e => e with { FontFamily = value == Fonts[0] ? string.Empty : value });
            }
        }
    }

    public decimal? FontSize { get => Number(Selected?.FontSize); set => Set("size", value, (e, n) => e with { FontSize = n }); }

    public bool Bold { get => Selected?.Bold == true; set => Change("bold", e => e with { Bold = value }); }

    public bool Italic { get => Selected?.Italic == true; set => Change("italic", e => e with { Italic = value }); }

    public TextAlign Align { get => Selected?.Align ?? TextAlign.Center; set => Change("align", e => e with { Align = value }); }

    public Color Color { get => ToColor(Selected?.Color); set => Change("color", e => e with { Color = ToThemeColor(value) }); }

    public Color Fill { get => ToColor(Selected?.Fill); set => Change("fill", e => e with { Fill = ToThemeColor(value) }); }

    public decimal? LineWidth { get => Number(Selected?.LineWidth); set => Set("line", value, (e, n) => e with { LineWidth = n }); }

    public decimal? X { get => Number(Selected?.X); set => Set("x", value, (e, n) => e with { X = n }); }

    public decimal? Y { get => Number(Selected?.Y); set => Set("y", value, (e, n) => e with { Y = n }); }

    public decimal? Width { get => Number(Selected?.Width); set => Set("width", value, (e, n) => e with { Width = n }); }

    public decimal? Height { get => Number(Selected?.Height); set => Set("height", value, (e, n) => e with { Height = n }); }

    /// <summary>Whether this slide has a colour of its own instead of the theme's background.</summary>
    public bool HasBackground
    {
        get => Page.Background is not null;
        set
        {
            if (value != HasBackground)
            {
                ChangePage("background", p => p with { Background = value ? Theme.BackgroundColor : null });
            }
        }
    }

    public Color Background
    {
        get => ToColor(Page.Background ?? Theme.BackgroundColor);
        set
        {
            if (HasBackground && ToThemeColor(value) != Page.Background)
            {
                ChangePage("background", p => p with { Background = ToThemeColor(value) });
            }
        }
    }

    private static decimal? Number(double? value) => value is { } v ? Math.Round((decimal)v, 1) : null;

    private static Color ToColor(ThemeColor? c) => c is { } v ? Color.FromArgb(v.A, v.R, v.G, v.B) : Colors.Transparent;

    private static ThemeColor ToThemeColor(Color c) => new(c.R, c.G, c.B, c.A);

    // A box shows one decimal: setting what it already shows is no change.
    private void Set(string what, decimal? value, Func<DesignElement, double, DesignElement> change)
    {
        if (value is { } v)
        {
            Change(what, e =>
            {
                var changed = change(e, (double)v).Clean();
                return (X, Y, Width, Height, FontSize, LineWidth) == (Number(changed.X), Number(changed.Y), Number(changed.Width), Number(changed.Height), Number(changed.FontSize), Number(changed.LineWidth)) ? e : changed;
            });
        }
    }

    /// <summary>Changes the selected element. Changes of the same thing in a row, such as typing or dragging, are undone together.</summary>
    public void Change(string what, Func<DesignElement, DesignElement> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (Selected is not { } selected)
        {
            return;
        }

        var changed = change(selected).Clean();
        if (changed != selected)
        {
            var at = ElementIndex;
            ChangePage($"{what}:{PageIndex}:{at}", p => p with { Elements = [.. p.Elements.Take(at), changed, .. p.Elements.Skip(at + 1)] });
        }
    }

    /// <summary>Ends a drag: the next one is undone on its own.</summary>
    public void EndChange() => _lastChange = null;

    private void ChangePage(string? what, Func<DesignPage, DesignPage> change)
    {
        var at = PageIndex;
        ChangePages(what, [.. Pages.Take(at), change(Page), .. Pages.Skip(at + 1)], at);
    }

    private void ChangePages(string? what, IReadOnlyList<DesignPage> pages, int index)
    {
        if (what is null || what != _lastChange)
        {
            _undo.Add((Pages, PageIndex));
            if (_undo.Count > MaxUndo)
            {
                _undo.RemoveAt(0);
            }
        }

        _lastChange = what;
        _redo.Clear();
        Show(pages, index);
    }

    private void Show(IReadOnlyList<DesignPage> pages, int index)
    {
        var (page, element, change) = (PageIndex, ElementIndex, _lastChange);
        Pages = pages;
        _showing = true;
        try
        {
            ShowThumbnails();
            PageIndex = Math.Clamp(index, 0, pages.Count - 1);
            ElementIndex = PageIndex == page && element < Page.Elements.Count ? element : -1;
        }
        finally
        {
            _showing = false;
        }

        _lastChange = change;
        Refresh();
    }

    // The list at the side drops its selection while a slide in it is replaced: that is no choice of the user.
    private bool _showing;

    // Only slides that changed are replaced, so the list keeps its place and selection.
    private void ShowThumbnails()
    {
        while (Thumbnails.Count > Pages.Count)
        {
            Thumbnails.RemoveAt(Thumbnails.Count - 1);
        }

        for (var i = 0; i < Pages.Count; i++)
        {
            if (i >= Thumbnails.Count)
            {
                Thumbnails.Add(Thumbnail(i));
            }
            else if (!ReferenceEquals(Thumbnails[i].Design, Pages[i]))
            {
                Thumbnails[i] = Thumbnail(i);
            }
        }
    }

    private Slide Thumbnail(int i) => new() { Label = $"{i + 1}", Design = Pages[i], Lines = Pages[i].Lines, IsProse = true };

    partial void OnPageIndexChanged(int value)
    {
        if (_showing || value < 0)
        {
            return;
        }

        ElementIndex = -1;
        _lastChange = null;
        Refresh();
    }

    partial void OnElementIndexChanged(int value)
    {
        if (_showing)
        {
            return;
        }

        _lastChange = null;
        Refresh();
    }

    private void Refresh()
    {
        // Everything shown follows from the pages and the two indexes.
        OnPropertyChanged(string.Empty);
        foreach (var command in new IRelayCommand[] { UndoCommand, RedoCommand, DeleteCommand, DuplicateCommand, ToFrontCommand, ToBackCommand, RemovePageCommand, PageUpCommand, PageDownCommand })
        {
            command.NotifyCanExecuteChanged();
        }
    }

    // ---- Commands ----

    private bool CanUndo => _undo.Count > 0;

    private bool CanRedo => _redo.Count > 0;

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo() => Back(_undo, _redo);

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo() => Back(_redo, _undo);

    private void Back(List<(IReadOnlyList<DesignPage> Pages, int Page)> from, List<(IReadOnlyList<DesignPage> Pages, int Page)> to)
    {
        var (pages, page) = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add((Pages, PageIndex));
        _lastChange = null;
        Show(pages, page);
    }

    private void Add(DesignElement element)
    {
        if (Page.Elements.Count >= DesignItem.MaxElements)
        {
            return;
        }

        ChangePage(null, p => p with { Elements = [.. p.Elements, element.Clean()] });
        ElementIndex = Page.Elements.Count - 1;
    }

    [RelayCommand]
    private void AddText() => Add(new DesignElement(DesignKind.Text) { Text = Loc.T("Text"), Color = Theme.FontColor });

    [RelayCommand]
    private void AddRectangle() => Add(new DesignElement(DesignKind.Rectangle) { Fill = new ThemeColor(40, 90, 160), Color = ThemeColor.White });

    [RelayCommand]
    private void AddEllipse() => Add(new DesignElement(DesignKind.Ellipse) { X = 35, Width = 30, Fill = new ThemeColor(40, 90, 160), Color = ThemeColor.White });

    [RelayCommand]
    private void AddLine() => Add(new DesignElement(DesignKind.Line) { Y = 50, Height = DesignElement.MinSize, LineWidth = 6 });

    [RelayCommand]
    private async Task AddPictureAsync()
    {
        if (await PickPicture() is { } path)
        {
            Add(new DesignElement(DesignKind.Picture) { Path = path, FileName = Path.GetFileName(path) });
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Delete()
    {
        var at = ElementIndex;
        ElementIndex = -1;
        ChangePage(null, p => p with { Elements = [.. p.Elements.Take(at), .. p.Elements.Skip(at + 1)] });
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Duplicate() => Add(Selected! with { X = Selected.X + 3, Y = Selected.Y + 3 });

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void ToFront() => Restack(Page.Elements.Count - 1);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void ToBack() => Restack(0);

    private void Restack(int to)
    {
        if (ElementIndex == to || Selected is not { } element)
        {
            return;
        }

        var elements = Page.Elements.ToList();
        elements.RemoveAt(ElementIndex);
        elements.Insert(to, element);
        ChangePage(null, p => p with { Elements = elements });
        ElementIndex = to;
    }

    [RelayCommand]
    private void AddPage() => InsertPage(new DesignPage([]) { Background = Page.Background });

    [RelayCommand]
    private void DuplicatePage() => InsertPage(Page with { });

    private void InsertPage(DesignPage page)
    {
        if (Pages.Count < DesignItem.MaxPages)
        {
            ChangePages(null, [.. Pages.Take(PageIndex + 1), page, .. Pages.Skip(PageIndex + 1)], PageIndex + 1);
        }
    }

    private bool CanRemovePage => Pages.Count > 1;

    [RelayCommand(CanExecute = nameof(CanRemovePage))]
    private void RemovePage() => ChangePages(null, [.. Pages.Take(PageIndex), .. Pages.Skip(PageIndex + 1)], PageIndex);

    private bool CanPageUp => PageIndex > 0;

    private bool CanPageDown => PageIndex < Pages.Count - 1;

    [RelayCommand(CanExecute = nameof(CanPageUp))]
    private void PageUp() => MovePage(-1);

    [RelayCommand(CanExecute = nameof(CanPageDown))]
    private void PageDown() => MovePage(1);

    private void MovePage(int by)
    {
        var pages = Pages.ToList();
        var page = pages[PageIndex];
        pages.RemoveAt(PageIndex);
        pages.Insert(PageIndex + by, page);
        ChangePages(null, pages, PageIndex + by);
    }
}
