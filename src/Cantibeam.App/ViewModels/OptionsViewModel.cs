using Cantibeam.App.Services;
using Cantibeam.Core.Settings;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cantibeam.App.ViewModels;

public sealed record UiThemeOption(UiTheme Value, string Label)
{
    public override string ToString() => Label;
}

public sealed record ScreenChoice(int Index, string Label)
{
    public override string ToString() => Label;
}

/// <summary>Edits a working copy of the settings; applied only on OK.</summary>
public sealed partial class OptionsViewModel : ViewModelBase
{
    private readonly AppSettings _settings;

    public OptionsViewModel(AppSettings settings, IReadOnlyList<string> screens, IEnumerable<string> themeNames, IEnumerable<string> bibleNames)
    {
        _settings = settings;
        ProjectorScreens = [new ScreenChoice(-1, Loc.T("Automatic (first non-primary screen)")), new ScreenChoice(-2, Loc.T("None")), .. screens.Select((s, i) => new ScreenChoice(i, s))];
        StageScreens = [new ScreenChoice(-2, Loc.T("None")), .. screens.Select((s, i) => new ScreenChoice(i, s))];
        ThemeNames = [.. themeNames];
        BibleThemeNames = [SameAsSongs, .. ThemeNames];
        BibleNames = [.. bibleNames];

        ProjectorScreen = ProjectorScreens.FirstOrDefault(s => s.Index == settings.ProjectorScreen) ?? ProjectorScreens[0];
        StageScreen = StageScreens.FirstOrDefault(s => s.Index == settings.StageScreen) ?? StageScreens[0];
        UiThemeChoice = UiThemes.FirstOrDefault(t => t.Value == settings.UiTheme) ?? UiThemes[0];
        Languages = [new Loc.Language(string.Empty, Loc.T("Automatic (system language)")), .. Loc.Languages];
        Language = Languages.FirstOrDefault(l => l.Code == (settings.Language ?? string.Empty)) ?? Languages[0];
        _originalLanguage = Language;
        DefaultThemeName = settings.DefaultThemeName;
        DefaultBibleThemeName = string.IsNullOrWhiteSpace(settings.DefaultBibleThemeName) ? SameAsSongs : settings.DefaultBibleThemeName;
        ItemThemesOverrideDefault = settings.ItemThemesOverrideDefault;
        DefaultBible = settings.DefaultBible;
        MaxLinesPerSlide = settings.MaxLinesPerSlide;
        MaxVersesPerSlide = settings.MaxVersesPerSlide;
        ShowSongFooter = settings.ShowSongFooter;
        CapitaliseFirstLetter = settings.CapitaliseFirstLetter;
        ChurchCcliNumber = settings.ChurchCcliNumber;
        FadeMilliseconds = settings.FadeMilliseconds;
        MinFontSize = (decimal)settings.MinFontSize;
        MaxFontSize = (decimal)settings.MaxFontSize;
        ClearLiveOnRemove = settings.ClearLiveOnRemove;
        AdvanceToNextItem = settings.AdvanceToNextItem;
        StageShowChords = settings.StageShowChords;
        LogoPath = settings.LogoPath;
        NdiEnabled = settings.NdiEnabled;
        NdiName = settings.NdiName;
        LogoSizePercent = settings.LogoSizePercent;
        RemoteEnabled = settings.RemoteEnabled;
        RemotePort = settings.RemotePort;
        HasRemotePassword = settings.RemotePasswordHash is not null;
        LyricsPageCustomHtml = settings.LyricsPageCustomHtml ?? string.Empty;
    }

    public IReadOnlyList<ScreenChoice> ProjectorScreens { get; }
    public IReadOnlyList<ScreenChoice> StageScreens { get; }
    public static readonly string SameAsSongs = Loc.T("(same as songs)");

    public IReadOnlyList<string> ThemeNames { get; }
    public IReadOnlyList<string> BibleThemeNames { get; }
    public IReadOnlyList<string> BibleNames { get; }
    public IReadOnlyList<UiThemeOption> UiThemes { get; } = [new(UiTheme.System, Loc.T("Same as the system")), new(UiTheme.Light, Loc.T("Light")), new(UiTheme.Dark, Loc.T("Dark"))];

    [ObservableProperty] public partial ScreenChoice ProjectorScreen { get; set; }
    [ObservableProperty] public partial ScreenChoice StageScreen { get; set; }
    [ObservableProperty] public partial UiThemeOption UiThemeChoice { get; set; }

    private readonly Loc.Language _originalLanguage;

    public IReadOnlyList<Loc.Language> Languages { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LanguageChanged))]
    public partial Loc.Language Language { get; set; }

    /// <summary>The language is applied when the program starts again.</summary>
    public bool LanguageChanged => Language != _originalLanguage;
    [ObservableProperty] public partial string DefaultThemeName { get; set; }
    [ObservableProperty] public partial string DefaultBibleThemeName { get; set; }
    [ObservableProperty] public partial bool ItemThemesOverrideDefault { get; set; }
    [ObservableProperty] public partial string? DefaultBible { get; set; }
    [ObservableProperty] public partial decimal? MaxLinesPerSlide { get; set; }
    [ObservableProperty] public partial decimal? MaxVersesPerSlide { get; set; }
    [ObservableProperty] public partial bool ShowSongFooter { get; set; }
    [ObservableProperty] public partial bool CapitaliseFirstLetter { get; set; }
    [ObservableProperty] public partial string ChurchCcliNumber { get; set; }
    [ObservableProperty] public partial decimal? FadeMilliseconds { get; set; }
    [ObservableProperty] public partial decimal? MinFontSize { get; set; }
    [ObservableProperty] public partial decimal? MaxFontSize { get; set; }
    [ObservableProperty] public partial bool ClearLiveOnRemove { get; set; }
    [ObservableProperty] public partial bool AdvanceToNextItem { get; set; }
    [ObservableProperty] public partial bool StageShowChords { get; set; }
    [ObservableProperty] public partial string? LogoPath { get; set; }
    [ObservableProperty] public partial bool NdiEnabled { get; set; }
    [ObservableProperty] public partial string NdiName { get; set; } = "Cantibeam";
    [ObservableProperty] public partial decimal? LogoSizePercent { get; set; }

    /// <summary>Asks for a picture file; set by the dialog service.</summary>
    public Func<Task<string?>>? PickImage { get; init; }

    [RelayCommand]
    private async Task ChooseLogoAsync()
    {
        if (PickImage is not null && await PickImage() is { } path)
        {
            LogoPath = path;
        }
    }

    [RelayCommand]
    private void RemoveLogo() => LogoPath = null;

    [ObservableProperty] public partial bool RemoteEnabled { get; set; }
    [ObservableProperty] public partial decimal? RemotePort { get; set; }

    /// <summary>A new remote control password; empty keeps the current one.</summary>
    [ObservableProperty] public partial string NewRemotePassword { get; set; } = string.Empty;

    public bool HasRemotePassword { get; }

    /// <summary>HTML added to the lyrics page, such as a statistics script.</summary>
    [ObservableProperty] public partial string LyricsPageCustomHtml { get; set; } = string.Empty;

    public string RemotePasswordHint => HasRemotePassword ? Loc.T("Leave empty to keep the current password") : Loc.T("Needed for the remote control");

    public void Apply()
    {
        _settings.ProjectorScreen = ProjectorScreen.Index;
        _settings.StageScreen = StageScreen.Index;
        _settings.UiTheme = UiThemeChoice.Value;
        _settings.Language = string.IsNullOrEmpty(Language.Code) ? null : Language.Code;
        _settings.DefaultThemeName = DefaultThemeName;
        _settings.DefaultBibleThemeName = DefaultBibleThemeName == SameAsSongs ? null : DefaultBibleThemeName;
        _settings.ItemThemesOverrideDefault = ItemThemesOverrideDefault;
        _settings.DefaultBible = DefaultBible;
        _settings.MaxLinesPerSlide = (int)Math.Clamp(MaxLinesPerSlide ?? 8, 0, 40);
        _settings.MaxVersesPerSlide = (int)Math.Clamp(MaxVersesPerSlide ?? 2, 1, 20);
        _settings.ShowSongFooter = ShowSongFooter;
        _settings.CapitaliseFirstLetter = CapitaliseFirstLetter;
        _settings.ChurchCcliNumber = ChurchCcliNumber.Trim();
        _settings.FadeMilliseconds = (int)Math.Clamp(FadeMilliseconds ?? 250, 0, 3000);
        var min = (double)Math.Clamp(MinFontSize ?? 24, 8, 200);
        var max = (double)Math.Clamp(MaxFontSize ?? 96, 8, 400);
        _settings.MinFontSize = Math.Min(min, max);
        _settings.MaxFontSize = Math.Max(min, max);
        _settings.ClearLiveOnRemove = ClearLiveOnRemove;
        _settings.AdvanceToNextItem = AdvanceToNextItem;
        _settings.StageShowChords = StageShowChords;
        _settings.LogoPath = string.IsNullOrWhiteSpace(LogoPath) ? null : LogoPath;
        _settings.LogoSizePercent = (int)Math.Clamp(LogoSizePercent ?? 50, 5, 100);
        _settings.NdiEnabled = NdiEnabled;
        _settings.NdiName = string.IsNullOrWhiteSpace(NdiName) ? "Cantibeam" : NdiName.Trim();
        _settings.RemoteEnabled = RemoteEnabled;
        _settings.RemotePort = (int)Math.Clamp(RemotePort ?? 1111, 1024, 65535);
        if (!string.IsNullOrEmpty(NewRemotePassword))
        {
            _settings.RemotePasswordHash = Core.Settings.RemotePassword.Hash(NewRemotePassword);
        }

        _settings.LyricsPageCustomHtml = string.IsNullOrWhiteSpace(LyricsPageCustomHtml) ? null : LyricsPageCustomHtml.Trim();
    }
}
