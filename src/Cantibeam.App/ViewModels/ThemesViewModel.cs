using System.Collections.ObjectModel;
using Avalonia.Media;
using Cantibeam.App.Services;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Themes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cantibeam.App.ViewModels;

/// <summary>Create, edit and delete projection themes with a live preview.</summary>
public sealed partial class ThemesViewModel : ViewModelBase
{
    private readonly AppServices _services;
    private readonly IDialogService _dialogs;
    private bool _loading;
    private readonly Func<IReadOnlyList<string>> _findCameras;

    public ThemesViewModel(AppServices services, IDialogService dialogs, Func<IReadOnlyList<string>>? findCameras = null)
    {
        _services = services;
        _dialogs = dialogs;
        _findCameras = findCameras ?? CaptureDevices.List;
        Fonts = SystemFonts();
        SelectedTheme = Themes.FirstOrDefault();
    }

    public ObservableCollection<Theme> Themes => _services.Themes;

    public IReadOnlyList<string> Fonts { get; }

    /// <summary>The fonts of this computer, by name.</summary>
    internal static IReadOnlyList<string> SystemFonts() => [.. FontManager.Current.SystemFonts.Select(f => f.Name).Order(StringComparer.CurrentCultureIgnoreCase)];

    public IReadOnlyList<TextPosition> Positions { get; } = Enum.GetValues<TextPosition>();

    public IReadOnlyList<TextAlign> Alignments { get; } = Enum.GetValues<TextAlign>();

    public IReadOnlyList<BackgroundKind> BackgroundKinds { get; } = [BackgroundKind.Color, BackgroundKind.Image, BackgroundKind.Video, BackgroundKind.Camera];

    /// <summary>The cameras to choose from for a camera background: the default one first, then those found on this computer.</summary>
    [ObservableProperty] public partial IReadOnlyList<CameraChoice> Cameras { get; private set; } = [CameraChoice.Default];

    // A drop-down whose list goes away (its row or window being taken down) sets null: the choice stays.
    public CameraChoice Camera
    {
        get;
        set
        {
            if (value is not null)
            {
                SetProperty(ref field, value);
            }
        }
    } = CameraChoice.Default;

    public bool IsCameraBackground => BackgroundKind == BackgroundKind.Camera;

    /// <summary>Why cameras cannot be opened on this computer, or null when they can.</summary>
    public string? CameraProblem { get; } = CaptureDevices.CameraProblem();

    public bool HasCameraProblem => IsCameraBackground && CameraProblem is not null;

    /// <summary>Video and camera backgrounds can fill the screen or keep their shape.</summary>
    public bool IsMovingBackground => BackgroundKind is BackgroundKind.Video or BackgroundKind.Camera;

    /// <summary>Looks for cameras again, keeping the chosen one in the list.</summary>
    [RelayCommand]
    private void FindCameras() => FillCameras(Camera.Device);

    private void FillCameras(string device)
    {
        List<CameraChoice> list = [CameraChoice.Default, .. _findCameras().Select(n => new CameraChoice(n, n))];
        if (list.All(c => c.Device != device))
        {
            list.Add(new CameraChoice(device, device));
        }

        Cameras = list;
        Camera = list.First(c => c.Device == device);
    }

    /// <summary>The transitions a theme can have; a theme from a file with another fade time gets its own entry.</summary>
    [ObservableProperty] public partial IReadOnlyList<TransitionChoice> Transitions { get; private set; } = TransitionChoice.Standard;

    // A drop-down whose list goes away (its row or window being taken down) sets null: the choice stays.
    public TransitionChoice Transition
    {
        get;
        set
        {
            if (value is not null)
            {
                SetProperty(ref field, value);
            }
        }
    } = TransitionChoice.Standard[0];

    public Slide SampleSlide { get; } = new()
    {
        Label = "Sample",
        Lines = ["Amazing grace, how sweet the sound", "That saved a wretch like me"],
        TranslationLines = ["Genade zo oneindig groot"],
        FooterLines = ["Amazing Grace", "John Newton"],
    };

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteCommand))]
    public partial Theme? SelectedTheme { get; set; }
    [ObservableProperty] public partial Theme? PreviewTheme { get; private set; }
    [ObservableProperty] public partial string Name { get; set; } = string.Empty;
    [ObservableProperty] public partial string FontFamily { get; set; } = "Noto Sans";
    [ObservableProperty] public partial Color FontColor { get; set; }
    [ObservableProperty] public partial bool Bold { get; set; }
    [ObservableProperty] public partial bool Italic { get; set; }
    [ObservableProperty] public partial bool Uppercase { get; set; }
    [ObservableProperty] public partial decimal? MarginPercent { get; set; }
    [ObservableProperty] public partial Color TranslateColor { get; set; }
    [ObservableProperty] public partial BackgroundKind BackgroundKind { get; set; }
    [ObservableProperty] public partial Color BackgroundColor { get; set; }
    [ObservableProperty] public partial string? BackgroundPath { get; set; }
    [ObservableProperty] public partial bool StretchVideo { get; set; } = true;

    public bool IsVideoBackground => BackgroundKind == BackgroundKind.Video;

    partial void OnBackgroundKindChanged(BackgroundKind value)
    {
        OnPropertyChanged(nameof(IsVideoBackground));
        OnPropertyChanged(nameof(IsCameraBackground));
        OnPropertyChanged(nameof(HasCameraProblem));
        OnPropertyChanged(nameof(IsMovingBackground));
        if (value == BackgroundKind.Camera && !_loading && Cameras.Count == 1)
        {
            FillCameras(Camera.Device);
        }
    }
    [ObservableProperty] public partial bool ShadowEnabled { get; set; }
    [ObservableProperty] public partial Color ShadowColor { get; set; }
    [ObservableProperty] public partial TextPosition Position { get; set; }
    [ObservableProperty] public partial TextAlign Alignment { get; set; }

    partial void OnSelectedThemeChanged(Theme? value)
    {
        if (value is null)
        {
            return;
        }

        _loading = true;
        Name = value.Name;
        FontFamily = value.FontFamily;
        FontColor = ToColor(value.FontColor);
        Bold = value.Bold;
        Italic = value.Italic;
        Uppercase = value.Uppercase;
        MarginPercent = (decimal)value.MarginPercent;
        TranslateColor = ToColor(value.TranslateFontColor);
        BackgroundKind = value.BackgroundKind;
        StretchVideo = value.StretchVideo;
        BackgroundColor = ToColor(value.BackgroundColor);
        BackgroundPath = value.BackgroundPath;
        if (value.BackgroundKind == BackgroundKind.Camera)
        {
            FillCameras(value.BackgroundPath ?? string.Empty);
        }

        ShadowEnabled = value.Shadow.Enabled;
        ShadowColor = ToColor(value.Shadow.Color);
        Position = value.Position;
        Alignment = value.Alignment;
        Transition = TransitionChoice.Standard.FirstOrDefault(t => t.Milliseconds == value.FadeMilliseconds) ?? TransitionChoice.Other(value.FadeMilliseconds!.Value);
        Transitions = TransitionChoice.Standard.Contains(Transition) ? TransitionChoice.Standard : [.. TransitionChoice.Standard, Transition];
        _loading = false;
        PreviewTheme = Build();
    }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (!_loading && e.PropertyName is not (nameof(PreviewTheme) or nameof(SelectedTheme)))
        {
            PreviewTheme = Build();
        }
    }

    private Theme Build() => (SelectedTheme ?? Theme.Default) with
    {
        Name = string.IsNullOrWhiteSpace(Name) ? Loc.T("Untitled") : Name.Trim(),
        FontFamily = FontFamily,
        FontColor = FromColor(FontColor),
        Bold = Bold,
        Italic = Italic,
        Uppercase = Uppercase,
        MarginPercent = (double)Math.Clamp(MarginPercent ?? 0, 0, 30),
        TranslateFontFamily = FontFamily,
        TranslateFontColor = FromColor(TranslateColor),
        BackgroundKind = BackgroundKind,
        BackgroundColor = FromColor(BackgroundColor),
        BackgroundPath = BackgroundKind switch
        {
            BackgroundKind.Image or BackgroundKind.Video => BackgroundPath,
            BackgroundKind.Camera => Camera.Device,
            _ => null,
        },
        StretchVideo = StretchVideo,
        Shadow = (SelectedTheme?.Shadow ?? new TextShadow()) with { Enabled = ShadowEnabled, Color = FromColor(ShadowColor) },
        Position = Position,
        Alignment = Alignment,
        FadeMilliseconds = Transition.Milliseconds,
    };

    [RelayCommand]
    private async Task SaveAsync()
    {
        var theme = Build();
        var renamedFrom = SelectedTheme is { } old && !string.Equals(old.Name, theme.Name, StringComparison.OrdinalIgnoreCase) ? old.Name : null;
        await _services.Songs.SaveThemeAsync(theme);
        if (renamedFrom is not null && await _dialogs.ConfirmAsync(Loc.T("Theme renamed"), Loc.F("Keep the old theme “{0}” as well?", renamedFrom), Loc.T("Keep")) is false)
        {
            await _services.Songs.DeleteThemeAsync(renamedFrom);
        }

        await _services.ReloadThemesAsync();
        SelectedTheme = Themes.FirstOrDefault(t => t.Name == theme.Name);
    }

    [RelayCommand]
    private void New()
    {
        SelectedTheme = null;
        _loading = true;
        Name = Loc.T("New theme");
        _loading = false;
        OnSelectedThemeChanged(Theme.Default with { Name = Loc.T("New theme") });
    }

    private bool CanDelete() => SelectedTheme is not null && Themes.Count > 1;

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private async Task DeleteAsync()
    {
        if (SelectedTheme is not { } theme || Themes.Count <= 1)
        {
            return;
        }

        if (await _dialogs.ConfirmAsync(Loc.T("Delete theme"), Loc.F("Delete the theme “{0}”?", theme.Name), Loc.T("Delete")))
        {
            await _services.Songs.DeleteThemeAsync(theme.Name);
            await _services.ReloadThemesAsync();
            SelectedTheme = Themes.FirstOrDefault();
        }
    }

    [RelayCommand]
    private async Task ChooseImageAsync()
    {
        var path = await _dialogs.OpenFileAsync(Loc.T("Background image"), new FileFilter(Loc.T("Images"), "*.png", "*.jpg", "*.jpeg", "*.bmp", "*.webp"));
        if (path is not null)
        {
            BackgroundPath = path;
            BackgroundKind = BackgroundKind.Image;
        }
    }

    [RelayCommand]
    private async Task ChooseVideoAsync()
    {
        var path = await _dialogs.OpenFileAsync(Loc.T("Background video"), new FileFilter(Loc.T("Videos"), "*.mp4", "*.m4v", "*.mov", "*.mkv", "*.webm", "*.avi", "*.wmv", "*.mpg", "*.mpeg"));
        if (path is not null)
        {
            BackgroundPath = path;
            BackgroundKind = BackgroundKind.Video;
        }
    }

    private static Color ToColor(ThemeColor c) => Color.FromArgb(c.A, c.R, c.G, c.B);

    private static ThemeColor FromColor(Color c) => new(c.R, c.G, c.B, c.A);
}

/// <summary>A theme's transition: how slides fade into each other, or null to use the fade time in Options.</summary>
public sealed record TransitionChoice(int? Milliseconds, string Label)
{
    public override string ToString() => Label;

    public static IReadOnlyList<TransitionChoice> Standard { get; } =
    [
        new(null, Loc.T("As set in Options")),
        new(0, Loc.T("Cut (no fade)")),
        new(300, Loc.T("Quick fade (0.3 s)")),
        new(800, Loc.T("Fade (0.8 s)")),
        new(2000, Loc.T("Slow fade (2 s)")),
    ];

    /// <summary>The transitions for all slides, in Options: no fade, or one that takes a time.</summary>
    public static IReadOnlyList<TransitionChoice> Times { get; } =
    [
        Standard[1],
        Standard[2],
        new(500, Loc.T("Fade (0.5 s)")),
        Standard[3],
        new(1200, Loc.T("Calm fade (1.2 s)")),
        Standard[4],
        new(3000, Loc.T("Very slow fade (3 s)")),
    ];

    /// <summary>A fade time read from a theme file that is not one of the standard ones.</summary>
    public static TransitionChoice Other(int milliseconds) => new(milliseconds, Loc.F("Fade of {0} ms", milliseconds));
}

/// <summary>A camera for a camera background; an empty device is the system's default camera.</summary>
public sealed record CameraChoice(string Device, string Label)
{
    public static CameraChoice Default { get; } = new(string.Empty, Loc.T("Default camera"));

    public override string ToString() => Label;
}
