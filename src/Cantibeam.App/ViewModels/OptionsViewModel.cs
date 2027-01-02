using Cantibeam.Ai;
using Cantibeam.App.Services;
using Cantibeam.Core.Security;
using Cantibeam.Core.Settings;
using Cantibeam.Core.Storage;
using Cantibeam.Mcp;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cantibeam.App.ViewModels;

public sealed record UiThemeOption(UiTheme Value, string Label)
{
    public override string ToString() => Label;
}

public sealed record StageLayoutChoice(StageLayout Value, string Label)
{
    public override string ToString() => Label;
}

public sealed record NoticePositionChoice(NoticePosition Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>A button above the live picture, and whether it is shown.</summary>
public sealed partial class LiveButtonChoice(LiveButton button, bool isShown) : ObservableObject
{
    public string Id => button.Id;

    public string Name => button.Name;

    [ObservableProperty] public partial bool IsShown { get; set; } = isShown;
}

public sealed record ProviderChoice(AiProvider Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>A screen in the Display list: its number now, and the key that finds it again (null for Automatic and None).</summary>
public sealed record ScreenChoice(int Index, string Label, string? Key = null)
{
    public override string ToString() => Label;
}

/// <summary>Edits a working copy of the settings; applied only on OK.</summary>
public sealed partial class OptionsViewModel : ViewModelBase
{
    private readonly AppSettings _settings;

    public OptionsViewModel(AppSettings settings, IReadOnlyList<ScreenInfo> screens, IEnumerable<string> themeNames, IEnumerable<string> bibleNames)
    {
        _settings = settings;
        ScreenChoice[] connected = [.. screens.Select((s, i) => new ScreenChoice(i, ScreenLabel(s, i), s.Key))];
        var overNdi = new ScreenChoice(ScreenMatcher.Ndi, Loc.T("NDI over the network (no screen needed)"));
        ProjectorScreens = [new ScreenChoice(-1, Loc.T("Automatic (first non-primary screen)")), new ScreenChoice(-2, Loc.T("None")), .. connected, .. Missing(screens, settings.ProjectorScreen, settings.ProjectorScreenKey), overNdi];
        StageScreens = [new ScreenChoice(-2, Loc.T("None")), .. connected, .. Missing(screens, settings.StageScreen, settings.StageScreenKey), overNdi];
        Output2Screens = [new ScreenChoice(-2, Loc.T("None")), .. connected, .. Missing(screens, settings.Output2Screen, settings.Output2ScreenKey), overNdi];
        ThemeNames = [.. themeNames];
        BibleThemeNames = [SameAsSongs, .. ThemeNames];
        BibleNames = [.. bibleNames];

        ProjectorScreen = Chosen(ProjectorScreens, screens, settings.ProjectorScreen, settings.ProjectorScreenKey);
        StageScreen = Chosen(StageScreens, screens, settings.StageScreen, settings.StageScreenKey);
        Output2Screen = Chosen(Output2Screens, screens, settings.Output2Screen, settings.Output2ScreenKey);
        Output2Themes = [SameAsProjector, .. ThemeNames];
        Output2Theme = settings.Output2ThemeName is { Length: > 0 } own && ThemeNames.Contains(own) ? own : SameAsProjector;
        Output2FollowsBlack = settings.Output2FollowsBlack;
        NdiSendsOutput2 = settings.NdiSendsOutput2;
        NdiTransparent = settings.NdiTransparent;
        UiThemeChoice = UiThemes.FirstOrDefault(t => t.Value == settings.UiTheme) ?? UiThemes[0];
        Languages = [new Loc.Language(string.Empty, Loc.T("Automatic (system language)")), .. Loc.Languages];
        Language = Languages.FirstOrDefault(l => l.Code == (settings.Language ?? string.Empty)) ?? Languages[0];
        _originalLanguage = Language;
        DefaultThemeName = settings.DefaultThemeName;
        DefaultBibleThemeName = string.IsNullOrWhiteSpace(settings.DefaultBibleThemeName) ? SameAsSongs : settings.DefaultBibleThemeName;
        ItemThemesOverrideDefault = settings.ItemThemesOverrideDefault;
        // With no choice saved, the Bible tab uses the first Bible: show that instead of an empty box.
        DefaultBible = BibleNames.FirstOrDefault(n => string.Equals(n, settings.DefaultBible, StringComparison.OrdinalIgnoreCase)) ?? (BibleNames.Count > 0 ? BibleNames[0] : null);
        MaxLinesPerSlide = settings.MaxLinesPerSlide;
        MaxVersesPerSlide = settings.MaxVersesPerSlide;
        ShowSongFooter = settings.ShowSongFooter;
        SongFooterFirstSlideOnly = settings.SongFooterFirstSlideOnly;
        CapitaliseFirstLetter = settings.CapitaliseFirstLetter;
        OwnWords = settings.OwnWords.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", Environment.NewLine, StringComparison.Ordinal);
        ChurchCcliNumber = settings.ChurchCcliNumber;
        LogSongUsage = settings.LogSongUsage;
        AutoBackup = settings.AutoBackup;
        CheckForUpdates = settings.CheckForUpdates;
        ReportPeriods = [.. Enum.GetValues<Core.Reports.ReportPeriod>().Select(p => new PeriodChoice(p, Core.Reports.UsageReports.Name(p)))];
        DefaultReportPeriod = ReportPeriods.FirstOrDefault(p => p.Period == settings.DefaultReportPeriod) ?? ReportPeriods[3];
        SongUsageKeepYears = Math.Clamp(settings.SongUsageKeepYears, 1, 100);
        AutoBackupKeep = Math.Clamp(settings.AutoBackupKeep, 1, AutomaticBackup.MaxKeep);
        AutoBackupFolder = settings.AutoBackupFolder;
        FadeMilliseconds = settings.FadeMilliseconds;
        LiveButtonChoices = [.. LiveButton.All.Select(b => new LiveButtonChoice(b, !settings.HiddenLiveButtons.Contains(b.Id)))];
        NoticePositionChoice = NoticePositions.FirstOrDefault(p => p.Value == settings.NoticePosition) ?? NoticePositions[0];
        MediaFadeOutMilliseconds = settings.MediaFadeOutMilliseconds;
        MinFontSize = (decimal)settings.MinFontSize;
        MaxFontSize = (decimal)settings.MaxFontSize;
        BibleMinFontSize = (decimal?)settings.BibleMinFontSize;
        BibleMaxFontSize = (decimal?)settings.BibleMaxFontSize;
        ClearLiveOnRemove = settings.ClearLiveOnRemove;
        AdvanceToNextItem = settings.AdvanceToNextItem;
        StageShowChords = settings.StageShowChords;
        StageShowClock = settings.StageShowClock;
        StageShowTimers = settings.StageShowTimers;
        StageLayoutChoice = StageLayouts.FirstOrDefault(l => l.Value == settings.StageLayout) ?? StageLayouts[0];
        StageTextPercent = StageText.Clamp(settings.StageTextPercent);
        LogoPath = settings.LogoPath;
        NdiEnabled = settings.NdiEnabled;
        NdiName = settings.NdiName;
        LogoSizePercent = settings.LogoSizePercent;
        RemoteEnabled = settings.RemoteEnabled;
        RemotePort = settings.RemotePort;
        RemoteControlPort = settings.RemoteControlPort;
        RemoteHttps = settings.RemoteHttps;
        HasRemotePassword = settings.RemotePasswordHash is not null;
        LyricsPageCustomHtml = settings.LyricsPageCustomHtml ?? string.Empty;
        LyricsPageShowTitle = settings.LyricsPageShowTitle;
        LyricsPageShowChords = settings.LyricsPageShowChords;
        LyricsPageShowPictures = settings.LyricsPageShowPictures;
        LyricsPageIdleText = settings.LyricsPageIdleText ?? string.Empty;
        var font = LyricsPageLook.NormaliseFont(settings.LyricsPageFont);
        LyricsPageFonts = [DeviceFont, .. LyricsPageLook.SuggestedFonts, .. font is null || LyricsPageLook.SuggestedFonts.Contains(font) ? [] : new[] { font }];
        LyricsPageFont = font ?? DeviceFont;
        LyricsPageTextSize = Math.Clamp(settings.LyricsPageTextSize, LyricsPageLook.MinTextSize, LyricsPageLook.MaxTextSize);
        LyricsPageTextColor = ParseColor(settings.LyricsPageTextColor, LyricsPageLook.DefaultTextColor);
        LyricsPageBackgroundColor = ParseColor(settings.LyricsPageBackgroundColor, LyricsPageLook.DefaultBackgroundColor);
        McpPort = settings.McpPort;
        McpToken = settings.McpTokenValue ?? string.Empty;
        McpEnabled = settings.McpEnabled;
        ControlToken = settings.ControlTokenValue ?? string.Empty;
        ControlApiEnabled = settings.ControlApiEnabled;
        StandbyEnabled = settings.StandbyEnabled;
        StandbyAddress = settings.StandbyAddress ?? string.Empty;
        StandbyToken = settings.StandbyTokenValue ?? string.Empty;
        StandbyTakeoverSeconds = Math.Clamp(settings.StandbyTakeoverSeconds, 2, 60);
        StandbyMirror = settings.StandbyMirror;
        StreamDeckEnabled = settings.StreamDeckEnabled;
        StreamDeckBrightness = settings.StreamDeckBrightness;
        var keys = Math.Clamp(settings.StreamDeckKeys.Count, StreamDeckKeysShown, 32);
        StreamDeckKeys = [.. StreamDeckLayout.For(settings, keys).Select((k, i) => new StreamDeckKeyRow(i + 1, k))];
        ShortcutRows = [.. ShortcutMap.Actions.Select(a => new ShortcutRow(a, settings.Shortcuts.TryGetValue(a.Id, out var stored) ? stored : a.Default))];
        foreach (var row in ShortcutRows)
        {
            row.PropertyChanged += (_, _) => OnPropertyChanged(nameof(ShortcutConflict));
        }

        MidiEnabled = settings.MidiEnabled;
        MidiRows = [.. settings.MidiMappings.Select(MidiMapping.Parse).OfType<MidiMapping>().Select(m => new MidiRow(m.Trigger, m.Key))];
        MidiDeviceNames = [];
        MidiOutputNames = [];
        SetSoundDevices([]);
        foreach (var bible in settings.OnlineBibles)
        {
            OnlineBibleRows.Add(new OnlineBibleRow(bible) { IsChosen = true });
        }

        ShowOnlineBibles();
        SignalRows = [.. settings.Signals.Select(Signal.Parse).OfType<Signal>()
            .Select(s => new SignalRow(Send) { Name = s.Name, Kind = SignalKindChoice.All.First(k => k.Kind == s.Kind), Target = s.Target })];
        _aiKeys = new Dictionary<string, string>(settings.AiApiKeys, StringComparer.Ordinal);
        AiProviderChoice = AiProviderChoices.FirstOrDefault(p => p.Value == settings.AiProvider) ?? AiProviderChoices[0];
        foreach (var (provider, model) in settings.AiModels)
        {
            if (Enum.TryParse<AiProvider>(provider, out var known))
            {
                _aiModels[known] = model;
            }
        }

        foreach (var (provider, model) in settings.AiLightModels)
        {
            if (Enum.TryParse<AiProvider>(provider, out var known))
            {
                _aiLightModels[known] = model;
            }
        }

        AiModel = settings.AiModel ?? _aiModels.GetValueOrDefault(AiProviderChoice.Value, string.Empty);
        AiLightModel = _aiLightModels.GetValueOrDefault(AiProviderChoice.Value, string.Empty);
        _aiModelProvider = AiProviderChoice.Value;
        AiBaseUrl = settings.AiBaseUrl ?? string.Empty;
        CaptionModel = settings.CaptionModel ?? string.Empty;
        VoskLibraryFolder = settings.VoskLibraryFolder;
        VoskModelFolder = settings.VoskModelFolder;
        TranslationPrompt = settings.TranslationPrompt ?? LyricsTranslator.DefaultPrompt;
        _loaded = true;
    }

    private static string ScreenLabel(ScreenInfo screen, int index) =>
        (string.IsNullOrWhiteSpace(screen.Name)
            ? Loc.F("Screen {0}: {1}x{2}", index + 1, screen.Width, screen.Height)
            : Loc.F("Screen {0}: {1} ({2}x{3})", index + 1, screen.Name.Trim(), screen.Width, screen.Height))
        + (screen.IsPrimary ? " " + Loc.T("(primary)") : string.Empty);

    /// <summary>A chosen screen that is not connected now stays in the list, so OK does not drop the choice.</summary>
    private static IEnumerable<ScreenChoice> Missing(IReadOnlyList<ScreenInfo> screens, int index, string? key)
    {
        if (index >= 0 && !string.IsNullOrEmpty(key) && ScreenMatcher.Find(screens, key, index) is null)
        {
            var name = key[..key.LastIndexOf('|')];
            var size = key[(key.LastIndexOf('|') + 1)..];
            yield return new ScreenChoice(index, Loc.F("{0} ({1}, not connected)", name == "?" ? Loc.F("Screen {0}", index + 1) : name, size), key);
        }
    }

    private static ScreenChoice Chosen(IReadOnlyList<ScreenChoice> choices, IReadOnlyList<ScreenInfo> screens, int index, string? key)
    {
        if (index < 0)
        {
            return choices.FirstOrDefault(c => c.Index == index) ?? choices[0];
        }

        return ScreenMatcher.Find(screens, key, index) is { } now
            ? choices.First(c => c.Index == now && c.Key is not null)
            : choices.FirstOrDefault(c => c.Key is not null && c.Key == key) ?? choices[0];
    }

    public IReadOnlyList<ScreenChoice> ProjectorScreens { get; }
    public IReadOnlyList<ScreenChoice> StageScreens { get; }

    public IReadOnlyList<ScreenChoice> Output2Screens { get; }

    /// <summary>The looks for output 2: the projector's, or one theme for every item.</summary>
    public IReadOnlyList<string> Output2Themes { get; }

    public static readonly string SameAsProjector = Loc.T("(same as the projector)");
    public static readonly string SameAsSongs = Loc.T("(same as songs)");

    public IReadOnlyList<string> ThemeNames { get; }
    public IReadOnlyList<string> BibleThemeNames { get; }
    public IReadOnlyList<string> BibleNames { get; }
    public IReadOnlyList<UiThemeOption> UiThemes { get; } = [new(UiTheme.System, Loc.T("Same as the system")), new(UiTheme.Light, Loc.T("Light")), new(UiTheme.Dark, Loc.T("Dark"))];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsNdiUsed))] public partial ScreenChoice ProjectorScreen { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsNdiUsed))] public partial ScreenChoice StageScreen { get; set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsNdiUsed))] public partial ScreenChoice Output2Screen { get; set; }

    /// <summary>Whether anything goes over NDI, so its name and transparency matter.</summary>
    public bool IsNdiUsed => NdiEnabled || ProjectorScreen?.Index == ScreenMatcher.Ndi || StageScreen?.Index == ScreenMatcher.Ndi || Output2Screen?.Index == ScreenMatcher.Ndi;

    [ObservableProperty] public partial string Output2Theme { get; set; }

    [ObservableProperty] public partial bool Output2FollowsBlack { get; set; }

    [ObservableProperty] public partial bool NdiSendsOutput2 { get; set; }

    /// <summary>The text on a transparent background, to lay over a camera picture.</summary>
    [ObservableProperty] public partial bool NdiTransparent { get; set; }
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

    [ObservableProperty] public partial bool SongFooterFirstSlideOnly { get; set; }
    [ObservableProperty] public partial bool CapitaliseFirstLetter { get; set; }

    /// <summary>The church's own words for the check of capitals in the song editor, one per line.</summary>
    [ObservableProperty] public partial string OwnWords { get; set; }

    /// <summary>The words of the standard list, to read which ones need not be added.</summary>
    public string StandardWords { get; } = string.Join(", ", Core.Lyrics.WordList.StandardFor(Loc.Current));
    [ObservableProperty] public partial string ChurchCcliNumber { get; set; }
    [ObservableProperty] public partial bool LogSongUsage { get; set; }
    /// <summary>How long one slide takes to fade into the next, in milliseconds; 0 changes at once.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Transition), nameof(Transitions))]
    public partial decimal? FadeMilliseconds { get; set; }

    /// <summary>The transitions to choose from: none, or a fade from quick to slow, and the time in use when it is another.</summary>
    public IReadOnlyList<TransitionChoice> Transitions =>
        TransitionChoice.Times.Any(t => t.Milliseconds == FadeTime) ? TransitionChoice.Times : [.. TransitionChoice.Times, TransitionChoice.Other(FadeTime)];

    /// <summary>The transition between slides, as a choice in <see cref="Transitions"/>.</summary>
    public TransitionChoice Transition
    {
        get => Transitions.First(t => t.Milliseconds == FadeTime);
        set
        {
            // A drop-down whose list goes away (the window being taken down) sets null: the choice stays.
            if (value?.Milliseconds is { } time)
            {
                FadeMilliseconds = time;
            }
        }
    }

    private int FadeTime => (int)Math.Clamp(FadeMilliseconds ?? 300, 0, Core.Themes.Theme.MaxFadeMilliseconds);

    [ObservableProperty] public partial decimal? MediaFadeOutMilliseconds { get; set; }
    [ObservableProperty] public partial decimal? MinFontSize { get; set; }

    /// <summary>The font size range of Bible text; empty uses the general range.</summary>
    [ObservableProperty] public partial decimal? BibleMinFontSize { get; set; }

    [ObservableProperty] public partial decimal? BibleMaxFontSize { get; set; }
    [ObservableProperty] public partial decimal? MaxFontSize { get; set; }
    [ObservableProperty] public partial bool ClearLiveOnRemove { get; set; }
    [ObservableProperty] public partial bool AdvanceToNextItem { get; set; }
    [ObservableProperty] public partial bool StageShowChords { get; set; }
    [ObservableProperty] public partial bool StageShowClock { get; set; }
    [ObservableProperty] public partial bool StageShowTimers { get; set; }

    public IReadOnlyList<StageLayoutChoice> StageLayouts { get; } =
    [
        new(StageLayout.Lyrics, Loc.T("Lyrics with the first line of the next slide")),
        new(StageLayout.LyricsAndNext, Loc.T("Lyrics with the whole next slide")),
        new(StageLayout.LyricsAndProjector, Loc.T("Lyrics with a picture of the projector")),
        new(StageLayout.ClockAndTimers, Loc.T("Large clock and timers, no lyrics")),
    ];

    [ObservableProperty] public partial StageLayoutChoice StageLayoutChoice { get; set; }

    /// <summary>The buttons above the live picture, to leave out those that are never used.</summary>
    public IReadOnlyList<LiveButtonChoice> LiveButtonChoices { get; }

    public IReadOnlyList<NoticePositionChoice> NoticePositions { get; } =
    [
        new(NoticePosition.Bottom, Loc.T("At the bottom")),
        new(NoticePosition.Middle, Loc.T("In the middle")),
        new(NoticePosition.Top, Loc.T("At the top")),
    ];

    [ObservableProperty] public partial NoticePositionChoice NoticePositionChoice { get; set; }

    [ObservableProperty] public partial decimal? StageTextPercent { get; set; }
    [ObservableProperty] public partial string? LogoPath { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsNdiUsed))] public partial bool NdiEnabled { get; set; }
    [ObservableProperty] public partial string NdiName { get; set; } = "Cantibeam";
    [ObservableProperty] public partial decimal? LogoSizePercent { get; set; }

    // ---- Reports ----

    public IReadOnlyList<PeriodChoice> ReportPeriods { get; }

    [ObservableProperty] public partial PeriodChoice DefaultReportPeriod { get; set; }
    [ObservableProperty] public partial decimal? SongUsageKeepYears { get; set; }

    // ---- Updates ----

    [ObservableProperty] public partial bool CheckForUpdates { get; set; }

    /// <summary>The version that is running, as shown on the Updates tab.</summary>
    public string CurrentVersion => Core.Updates.UpdateCheck.Display(UpdateChecker.CurrentVersion);

    // ---- Backups ----

    [ObservableProperty] public partial bool AutoBackup { get; set; }
    [ObservableProperty] public partial decimal? AutoBackupKeep { get; set; }

    /// <summary>The folder chosen for automatic backups; null keeps them in the data folder.</summary>
    [ObservableProperty] public partial string? AutoBackupFolder { get; set; }

    /// <summary>The backups folder in the data folder, shown when no other folder is chosen.</summary>
    public string DefaultBackupFolder { get; init; } = string.Empty;

    /// <summary>Asks for a folder; set by the dialog service.</summary>
    public Func<Task<string?>>? PickFolder { get; init; }

    [RelayCommand]
    private async Task ChooseBackupFolderAsync()
    {
        if (PickFolder is not null && await PickFolder() is { } folder)
        {
            AutoBackupFolder = folder;
        }
    }

    [RelayCommand]
    private void UseDefaultBackupFolder() => AutoBackupFolder = null;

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

    // ---- AI assistants (MCP) ----

    /// <summary>Copies text to the clipboard; set by the dialog service.</summary>
    public Func<string, Task>? CopyText { get; init; }

    [ObservableProperty] public partial bool McpEnabled { get; set; }
    [ObservableProperty] public partial decimal? McpPort { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMcpToken))]
    public partial string McpToken { get; set; } = string.Empty;

    public bool HasMcpToken => !string.IsNullOrEmpty(McpToken);

    /// <summary>"Copied." after a copy button, so it is clear something happened.</summary>
    [ObservableProperty] public partial string McpCopyStatus { get; set; } = string.Empty;

    public string McpEndpoint => McpServerHost.Endpoint(McpPortValue);

    private int McpPortValue => (int)Math.Clamp(McpPort ?? McpServerHost.DefaultPort, 1024, 65535);

    // Switching on needs no technical steps: a token is made at once.
    partial void OnMcpEnabledChanged(bool value)
    {
        if (value && string.IsNullOrEmpty(McpToken))
        {
            McpToken = BearerToken.Generate();
        }
    }

    partial void OnMcpPortChanged(decimal? value) => OnPropertyChanged(nameof(McpEndpoint));

    [RelayCommand]
    private void NewMcpToken()
    {
        McpToken = BearerToken.Generate();
        McpCopyStatus = Loc.T("A new token was made. Assistants set up with the old one need the new setup.");
    }

    [RelayCommand]
    private Task CopyMcpTokenAsync() => CopyAsync(McpToken);

    [RelayCommand]
    private Task CopyClaudeCodeSetupAsync() => CopyAsync(McpServerHost.ClaudeCodeCommand(McpPortValue, McpToken));

    [RelayCommand]
    private Task CopyCodexSetupAsync() => CopyAsync(McpServerHost.CodexConfig(McpPortValue, McpToken));

    [RelayCommand]
    private Task CopyOpenCodeSetupAsync() => CopyAsync(McpServerHost.OpenCodeConfig(McpPortValue, McpToken));

    private async Task CopyAsync(string text)
    {
        if (CopyText is null || string.IsNullOrEmpty(McpToken))
        {
            return;
        }

        await CopyText(text);
        McpCopyStatus = Loc.T("Copied.");
    }

    // ---- Control API (Stream Deck, Bitfocus Companion) ----

    [ObservableProperty] public partial bool ControlApiEnabled { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasControlToken))]
    public partial string ControlToken { get; set; } = string.Empty;

    public bool HasControlToken => !string.IsNullOrEmpty(ControlToken);

    [ObservableProperty] public partial string ControlCopyStatus { get; set; } = string.Empty;

    /// <summary>Where control tools connect: the remote control's port on this computer.</summary>
    public string ControlAddress => Loc.F("Address: this computer's network address, port {0} ({1}). Turn on the lyrics page and remote above as well.",
        (int)Math.Clamp(RemoteControlPort ?? 1113, 1024, 65535), RemoteHttps ? "https" : "http");

    partial void OnControlApiEnabledChanged(bool value)
    {
        if (value && string.IsNullOrEmpty(ControlToken))
        {
            ControlToken = BearerToken.Generate();
        }
    }

    [RelayCommand]
    private void NewControlToken()
    {
        ControlToken = BearerToken.Generate();
        ControlCopyStatus = Loc.T("A new token was made. Enter it in the Stream Deck plugin or Companion again.");
    }

    [RelayCommand]
    private async Task CopyControlTokenAsync()
    {
        if (CopyText is not null && HasControlToken)
        {
            await CopyText(ControlToken);
            ControlCopyStatus = Loc.T("Copied.");
        }
    }

    // ---- Standby computer ----

    [ObservableProperty] public partial bool StandbyEnabled { get; set; }

    [ObservableProperty] public partial string StandbyAddress { get; set; } = string.Empty;

    [ObservableProperty] public partial string StandbyToken { get; set; } = string.Empty;

    [ObservableProperty] public partial decimal? StandbyTakeoverSeconds { get; set; } = 5;

    [ObservableProperty] public partial bool StandbyMirror { get; set; }

    /// <summary>A problem with the standby address as typed, or empty.</summary>
    public string StandbyAddressProblem =>
        !StandbyEnabled || StandbyAddressUri(StandbyAddress) is not null ? string.Empty
        : Loc.T("Type the main computer's remote control address, for example https://192.168.1.20:1113.");

    partial void OnStandbyAddressChanged(string value) => OnPropertyChanged(nameof(StandbyAddressProblem));

    partial void OnStandbyEnabledChanged(bool value) => OnPropertyChanged(nameof(StandbyAddressProblem));

    /// <summary>The address as typed, with https:// and the default port added when left out; null when it is no address.</summary>
    public static Uri? StandbyAddressUri(string? text)
    {
        var typed = text?.Trim() ?? string.Empty;
        if (typed.Length == 0)
        {
            return null;
        }

        if (!typed.Contains("://", StringComparison.Ordinal))
        {
            typed = "https://" + typed;
        }

        if (!Uri.TryCreate(typed, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || string.IsNullOrEmpty(uri.Host))
        {
            return null;
        }

        return uri.IsDefaultPort && !typed.Contains(":" + uri.Port, StringComparison.Ordinal)
            ? new UriBuilder(uri) { Port = 1113 }.Uri
            : uri;
    }

    // ---- Stream Deck plugged into this computer ----

    /// <summary>The keys Options shows: those of a Stream Deck or MK.2; an XL's other keys keep their layout.</summary>
    public const int StreamDeckKeysShown = 15;

    /// <summary>The keyboard shortcut of each action.</summary>
    public IReadOnlyList<ShortcutRow> ShortcutRows { get; }

    /// <summary>A shortcut that two actions share, or empty: only one of them would run.</summary>
    public string ShortcutConflict
    {
        get
        {
            var shared = ShortcutRows.SelectMany(r => ShortcutMap.Parse(r.Gestures).Select(g => (Gesture: g.ToString(), r.Label)))
                .GroupBy(x => x.Gesture).FirstOrDefault(g => g.Count() > 1);
            return shared is null ? string.Empty : Loc.F("{0} is the shortcut of both {1} and {2}.", shared.Key, shared.First().Label, shared.Skip(1).First().Label);
        }
    }

    [RelayCommand]
    private void ResetShortcuts()
    {
        foreach (var row in ShortcutRows)
        {
            row.Gestures = row.Action.Default;
        }
    }

    [ObservableProperty] public partial bool MidiEnabled { get; set; }

    /// <summary>The MIDI inputs to choose from: the first one found, then those of this computer.</summary>
    public IReadOnlyList<CameraChoice> MidiDevices { get; private set; } = [];

    [ObservableProperty] public partial CameraChoice? MidiDevice { get; set; }

    /// <summary>The names of the MIDI inputs of this computer; set when the window opens.</summary>
    public IReadOnlyList<string> MidiDeviceNames
    {
        get => [.. MidiDevices.Skip(1).Select(d => d.Device)];
        init
        {
            var current = _settings.MidiDevice ?? string.Empty;
            List<CameraChoice> choices = [new(string.Empty, Loc.T("The first MIDI device found")), .. value.Select(n => new CameraChoice(n, n))];
            if (choices.All(c => !string.Equals(c.Device, current, StringComparison.OrdinalIgnoreCase)))
            {
                choices.Add(new CameraChoice(current, current));
            }

            MidiDevices = choices;
            MidiDevice = choices.First(c => string.Equals(c.Device, current, StringComparison.OrdinalIgnoreCase));
        }
    }

    public System.Collections.ObjectModel.ObservableCollection<MidiRow> MidiRows { get; }

    // ---- Online Bibles ----

    private bool _removeApiBibleKey;

    /// <summary>A new API.Bible key; empty keeps the one that is stored, which is never shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ApiBibleKeyState))]
    [NotifyCanExecuteChangedFor(nameof(FindOnlineBiblesCommand), nameof(RemoveApiBibleKeyCommand))]
    public partial string NewApiBibleKey { get; set; } = string.Empty;

    private string? ApiBibleKeyNow => !string.IsNullOrWhiteSpace(NewApiBibleKey) ? NewApiBibleKey.Trim() : _removeApiBibleKey ? null : _settings.ApiBibleKeyValue;

    public bool HasApiBibleKey => ApiBibleKeyNow is not null;

    public string ApiBibleKeyState => HasApiBibleKey ? Loc.T("A key is stored") : Loc.T("No key yet");

    /// <summary>Every Bible found or chosen; <see cref="OnlineBiblesShown"/> are those that match the filter.</summary>
    private List<OnlineBibleRow> OnlineBibleRows { get; } = [];

    public System.Collections.ObjectModel.ObservableCollection<OnlineBibleRow> OnlineBiblesShown { get; } = [];

    /// <summary>Part of a language or name, to find a Bible in the long list.</summary>
    [ObservableProperty] public partial string OnlineBibleFilter { get; set; } = string.Empty;

    [ObservableProperty] public partial string OnlineBibleStatus { get; private set; } = string.Empty;

    /// <summary>Lists the Bibles a key may read; tests put their own here.</summary>
    public Func<string, Task<IReadOnlyList<Core.Bible.OnlineBibleInfo>>> ListOnlineBibles { get; init; } = async key =>
    {
        using var client = new Core.Bible.ApiBibleClient(key);
        return await client.ListAsync();
    };

    partial void OnOnlineBibleFilterChanged(string value) => ShowOnlineBibles();

    private void ShowOnlineBibles()
    {
        var filter = OnlineBibleFilter.Trim();
        OnlineBiblesShown.Clear();
        foreach (var row in OnlineBibleRows.Where(r => filter.Length == 0 || r.Label.Contains(filter, StringComparison.CurrentCultureIgnoreCase)).OrderByDescending(r => r.IsChosen).Take(200))
        {
            OnlineBiblesShown.Add(row);
        }
    }

    [RelayCommand(CanExecute = nameof(HasApiBibleKey))]
    private async Task FindOnlineBiblesAsync()
    {
        OnlineBibleStatus = Loc.T("Asking API.Bible...");
        try
        {
            var found = await ListOnlineBibles(ApiBibleKeyNow!);
            var chosen = OnlineBibleRows.Where(r => r.IsChosen).ToDictionary(r => r.Info.Id);
            OnlineBibleRows.Clear();
            OnlineBibleRows.AddRange(chosen.Values);
            OnlineBibleRows.AddRange(found.Where(b => !chosen.ContainsKey(b.Id)).Select(b => new OnlineBibleRow(b)));
            OnlineBibleStatus = Loc.F("{0} Bibles found.", found.Count);
            ShowOnlineBibles();
        }
        catch (Core.Bible.OnlineBibleException ex)
        {
            OnlineBibleStatus = ex.Message;
        }
    }

    [RelayCommand(CanExecute = nameof(HasApiBibleKey))]
    private void RemoveApiBibleKey()
    {
        _removeApiBibleKey = true;
        NewApiBibleKey = string.Empty;
        OnPropertyChanged(nameof(ApiBibleKeyState));
        FindOnlineBiblesCommand.NotifyCanExecuteChanged();
        RemoveApiBibleKeyCommand.NotifyCanExecuteChanged();
    }

    // ---- Sound ----

    /// <summary>The sound devices to choose from: the system's own choice, then those of this computer.</summary>
    [ObservableProperty] public partial IReadOnlyList<CameraChoice> SoundDevices { get; private set; } = [];

    [ObservableProperty] public partial CameraChoice? SoundDevice { get; set; }

    /// <summary>Fills the list once the devices are known; asking VLC for them takes a moment.</summary>
    public async Task LoadSoundDevicesAsync(Task<IReadOnlyList<(string Id, string Name)>> devices)
    {
        ArgumentNullException.ThrowIfNull(devices);
        SetSoundDevices(await devices);
    }

    private void SetSoundDevices(IReadOnlyList<(string Id, string Name)> devices)
    {
        var current = SoundDevice is { } chosen ? chosen.Device : _settings.SoundDevice ?? string.Empty;
        List<CameraChoice> choices = [new(string.Empty, Loc.T("The computer's default")), .. devices.Select(d => new CameraChoice(d.Id, d.Name))];
        if (choices.All(c => c.Device != current))
        {
            choices.Add(new CameraChoice(current, Loc.T("The chosen device (not connected now)")));
        }

        SoundDevices = choices;
        SoundDevice = choices.First(c => c.Device == current);
    }

    // ---- Signals ----

    /// <summary>The MIDI outputs to choose from: the first one found, then those of this computer.</summary>
    public IReadOnlyList<CameraChoice> MidiOutputs { get; private set; } = [];

    [ObservableProperty] public partial CameraChoice? MidiOutput { get; set; }

    /// <summary>The names of the MIDI outputs of this computer; set when the window opens.</summary>
    public IReadOnlyList<string> MidiOutputNames
    {
        get => [.. MidiOutputs.Skip(1).Select(d => d.Device)];
        set
        {
            var current = _settings.MidiOutputDevice ?? string.Empty;
            List<CameraChoice> choices = [new(string.Empty, Loc.T("The first MIDI device found")), .. value.Select(n => new CameraChoice(n, n))];
            if (choices.All(c => !string.Equals(c.Device, current, StringComparison.OrdinalIgnoreCase)))
            {
                choices.Add(new CameraChoice(current, current)); // Not plugged in now: kept.
            }

            MidiOutputs = choices;
            MidiOutput = choices.First(c => string.Equals(c.Device, current, StringComparison.OrdinalIgnoreCase));
        }
    }

    public System.Collections.ObjectModel.ObservableCollection<SignalRow> SignalRows { get; }

    /// <summary>Sends a signal for the Test button; set by the dialog.</summary>
    public Func<Signal, Task<string?>>? SendSignal { get; set; }

    private Task<string?> Send(Signal signal) => SendSignal?.Invoke(signal) ?? Task.FromResult<string?>(null);

    [RelayCommand]
    private void AddSignal() => SignalRows.Add(new SignalRow(Send));

    [RelayCommand]
    private void RemoveSignal(SignalRow? row)
    {
        if (row is not null)
        {
            SignalRows.Remove(row);
        }
    }

    /// <summary>The note or controller pressed last on the MIDI device, to add it as a row.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LastMidiText))]
    [NotifyCanExecuteChangedFor(nameof(AddLastMidiCommand))]
    public partial MidiTrigger? LastMidi { get; private set; }

    public string LastMidiText => LastMidi is { } last ? Loc.F("Last pressed: {0}", last) : Loc.T("Press a pad or key on the MIDI device to see its note here.");

    /// <summary>Called when a note or controller is pressed while Options is open.</summary>
    public void Heard(MidiTrigger trigger) => LastMidi = trigger;

    private bool HasLastMidi() => LastMidi is not null;

    /// <summary>Adds a row for the note pressed last, or selects its row when it has one.</summary>
    [RelayCommand(CanExecute = nameof(HasLastMidi))]
    private void AddLastMidi()
    {
        var trigger = LastMidi!.ToString();
        if (MidiRows.All(r => !string.Equals(MidiTrigger.Parse(r.Trigger)?.ToString(), trigger, StringComparison.Ordinal)))
        {
            MidiRows.Add(new MidiRow(LastMidi, new StreamDeckKey("next")));
        }
    }

    [RelayCommand]
    private void AddMidiRow() => MidiRows.Add(new MidiRow(null, new StreamDeckKey("next")));

    [RelayCommand]
    private void RemoveMidiRow(MidiRow? row)
    {
        if (row is not null)
        {
            MidiRows.Remove(row);
        }
    }

    [ObservableProperty] public partial bool StreamDeckEnabled { get; set; }

    [ObservableProperty] public partial decimal? StreamDeckBrightness { get; set; }

    public IReadOnlyList<StreamDeckKeyRow> StreamDeckKeys { get; private set; }

    public IReadOnlyList<StreamDeckActionChoice> StreamDeckActions => StreamDeckActionChoice.All;

    /// <summary>Puts every key back to the layout Cantibeam starts with.</summary>
    [RelayCommand]
    private void ResetStreamDeckKeys()
    {
        var defaults = StreamDeckLayout.Default(StreamDeckKeys.Count);
        for (var i = 0; i < StreamDeckKeys.Count; i++)
        {
            StreamDeckKeys[i].Choice = StreamDeckActionChoice.All.First(c => c.Action == defaults[i].Action);
            StreamDeckKeys[i].Argument = defaults[i].Argument ?? string.Empty;
        }
    }

    // ---- AI service (translating, sections, reading songs, schedules) ----

    private readonly Dictionary<string, string> _aiKeys;
    private readonly bool _loaded;

    // Models typed in this window, per provider, so switching away and back keeps them.
    private readonly Dictionary<AiProvider, string> _aiModels = [];
    private readonly Dictionary<AiProvider, string> _aiLightModels = [];

    private AiProvider _aiModelProvider;

    public IReadOnlyList<ProviderChoice> AiProviderChoices { get; } =
    [
        new(AiProvider.None, Loc.T("Off")),
        new(AiProvider.Claude, "Claude (Anthropic)"),
        new(AiProvider.OpenAI, "ChatGPT (OpenAI)"),
        new(AiProvider.Gemini, "Gemini (Google)"),
        new(AiProvider.DeepSeek, "DeepSeek"),
        new(AiProvider.Mistral, "Mistral"),
        new(AiProvider.OpenRouter, "OpenRouter"),
        new(AiProvider.Custom, Loc.T("Other server (OpenAI-compatible, such as Ollama or LM Studio)")),
    ];

    // A drop-down whose list goes away (its row or window being taken down) sets null: the choice stays.
    public ProviderChoice AiProviderChoice
    {
        get;
        set
        {
            if (value is null || !SetProperty(ref field, value))
            {
                return;
            }

            foreach (var name in (string[])[nameof(AiEnabled), nameof(AiIsCustom), nameof(AiModelHint), nameof(AiKeyHint), nameof(AiKeyPage), nameof(AiKeyPageUri), nameof(HasAiKeyPage), nameof(HasAiKey)])
            {
                OnPropertyChanged(name);
            }

            OnAiProviderChoiceChanged(value);
        }
    } = null!;

    public bool AiEnabled => AiProviderChoice.Value != AiProvider.None;

    public bool AiIsCustom => AiProviderChoice.Value == AiProvider.Custom;

    [ObservableProperty] public partial string AiModel { get; set; } = string.Empty;

    /// <summary>An optional lighter model for small tasks that are asked often; empty uses <see cref="AiModel"/>.</summary>
    [ObservableProperty] public partial string AiLightModel { get; set; } = string.Empty;

    [ObservableProperty] public partial string AiBaseUrl { get; set; } = string.Empty;

    /// <summary>The speech recognition model for live captions; empty for the service's default.</summary>
    [ObservableProperty] public partial string CaptionModel { get; set; } = string.Empty;

    /// <summary>The folder with the Vosk library, for following the singing; null when not chosen.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VoskNote))]
    public partial string? VoskLibraryFolder { get; set; }

    /// <summary>The folder with the Vosk speech model.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VoskNote))]
    public partial string? VoskModelFolder { get; set; }

    /// <summary>Asks for a folder under a title; set by the dialog service.</summary>
    public Func<string, Task<string?>>? PickFolderFor { get; init; }

    public string VoskLibraryHint => Loc.F("The folder that holds {0}", Services.VoskWordRecognizer.LibraryFile(Core.Themes.CaptureDevice.CurrentPlatform));

    /// <summary>What is still missing before the singing can be followed; empty when both folders are right.</summary>
    public string VoskNote =>
        string.IsNullOrWhiteSpace(VoskLibraryFolder) && string.IsNullOrWhiteSpace(VoskModelFolder) ? string.Empty
        : Services.VoskWordRecognizer.FindLibrary(VoskLibraryFolder) is null ? Loc.F("The folder holds no {0}.", Services.VoskWordRecognizer.LibraryFile(Core.Themes.CaptureDevice.CurrentPlatform))
        : Services.VoskWordRecognizer.FindModel(VoskModelFolder) is null ? Loc.T("The folder holds no Vosk speech model.")
        : Loc.T("Ready: turn it on with Projection > Follow the singing (beta).");

    [RelayCommand]
    private async Task ChooseVoskLibraryAsync()
    {
        if (PickFolderFor is not null && await PickFolderFor(Loc.T("Folder with the Vosk library")) is { } folder)
        {
            VoskLibraryFolder = folder;
        }
    }

    [RelayCommand]
    private async Task ChooseVoskModelAsync()
    {
        if (PickFolderFor is not null && await PickFolderFor(Loc.T("Folder with the Vosk speech model")) is { } folder)
        {
            VoskModelFolder = folder;
        }
    }

    [RelayCommand]
    private void ClearVosk()
    {
        VoskLibraryFolder = null;
        VoskModelFolder = null;
    }

    /// <summary>A new key for the chosen provider; empty keeps the stored one.</summary>
    [ObservableProperty] public partial string NewAiApiKey { get; set; } = string.Empty;

    [ObservableProperty] public partial string TranslationPrompt { get; set; } = string.Empty;

    public string CustomServerExample => "http://localhost:11434/v1";

    // In code rather than the view: the placeholders' braces would be read as a binding there.
    public string TranslationPromptHelp => Loc.T("{language}, {title} and {author} are replaced by the language asked for and the song's title and author. The lyrics follow these instructions, without chord lines. Section titles such as Verse 1 must stay unchanged, or the translation will not follow the song's sequence.");

    public string AiModelHint => AiIsCustom
        ? Loc.T("Needed, for example llama3.1")
        : Loc.F("Empty uses {0}", AiProviders.DefaultModel(AiProviderChoice.Value));

    public bool HasAiKey => _aiKeys.ContainsKey(AiProviderChoice.Value.ToString());

    public string AiKeyHint => HasAiKey
        ? Loc.T("Leave empty to keep the current key")
        : AiIsCustom ? Loc.T("Only if the server asks for one") : Loc.T("Needed for this service");

    public string? AiKeyPage => AiProviders.KeyPage(AiProviderChoice.Value);

    public bool HasAiKeyPage => AiKeyPage is not null;

    public Uri? AiKeyPageUri => AiKeyPage is null ? null : new Uri(AiKeyPage);

    // Only Windows has a built-in store to encrypt the key with; elsewhere the user must know it is not.
    public string AiKeyStorageNote => OperatingSystem.IsWindows()
        ? Loc.T("The key is stored encrypted for your Windows account.")
        : Loc.T("On this system the key is not encrypted, only encoded in the settings file. Keep your user folder private.");

    // Each provider has its own model names: a model typed for one would fail on another.
    private void OnAiProviderChoiceChanged(ProviderChoice value)
    {
        if (_loaded)
        {
            _aiModels[_aiModelProvider] = AiModel;
            _aiLightModels[_aiModelProvider] = AiLightModel;
            _aiModelProvider = value.Value;
            AiModel = _aiModels.GetValueOrDefault(value.Value, string.Empty);
            AiLightModel = _aiLightModels.GetValueOrDefault(value.Value, string.Empty);
            NewAiApiKey = string.Empty;
        }
    }

    [RelayCommand]
    private void RemoveAiKey()
    {
        _aiKeys.Remove(AiProviderChoice.Value.ToString());
        NewAiApiKey = string.Empty;
        OnPropertyChanged(nameof(HasAiKey));
        OnPropertyChanged(nameof(AiKeyHint));
    }

    [RelayCommand]
    private void ResetTranslationPrompt() => TranslationPrompt = LyricsTranslator.DefaultPrompt;

    private static string NormaliseNewlines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();

    [ObservableProperty] public partial bool RemoteEnabled { get; set; }
    [ObservableProperty] public partial decimal? RemotePort { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ControlAddress))]
    public partial decimal? RemoteControlPort { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ControlAddress))]
    public partial bool RemoteHttps { get; set; }

    /// <summary>What HTTPS means for the phones, with the certificate's fingerprint once there is one.</summary>
    public string RemoteHttpsHelp =>
        Loc.T("Cantibeam makes its own certificate, so a phone warns the first time it opens the remote control; accept it once. The lyrics page stays plain HTTP. Without encryption the password can be read on the network.")
        + (string.IsNullOrEmpty(RemoteCertificateFingerprint) ? string.Empty : " " + Loc.F("Certificate fingerprint (SHA-256): {0}", RemoteCertificateFingerprint));

    /// <summary>The fingerprint of the remote control's certificate, to compare with what a phone shows; empty before it exists.</summary>
    public string RemoteCertificateFingerprint { get; init; } = string.Empty;

    /// <summary>A new remote control password; empty keeps the current one.</summary>
    [ObservableProperty] public partial string NewRemotePassword { get; set; } = string.Empty;

    public bool HasRemotePassword { get; }

    /// <summary>HTML added to the lyrics page, such as a statistics script.</summary>
    [ObservableProperty] public partial string LyricsPageCustomHtml { get; set; } = string.Empty;

    /// <summary>Show the title at the top of the lyrics page.</summary>
    [ObservableProperty] public partial bool LyricsPageShowTitle { get; set; } = true;

    /// <summary>Offer the Chords check box on the lyrics page; without it songs always show their translation.</summary>
    [ObservableProperty] public partial bool LyricsPageShowChords { get; set; } = true;

    /// <summary>Show live pictures and slides of presentations on the lyrics page.</summary>
    [ObservableProperty] public partial bool LyricsPageShowPictures { get; set; } = true;

    /// <summary>Text the lyrics page shows while nothing is live.</summary>
    [ObservableProperty] public partial string LyricsPageIdleText { get; set; } = string.Empty;

    // ---- Lyrics page look ----

    /// <summary>The first font choice: no font named, so each phone uses its own.</summary>
    public static readonly string DeviceFont = Loc.T("(the device's own font)");

    public IReadOnlyList<string> LyricsPageFonts { get; }

    [ObservableProperty] public partial string LyricsPageFont { get; set; }
    [ObservableProperty] public partial decimal? LyricsPageTextSize { get; set; }
    [ObservableProperty] public partial Avalonia.Media.Color LyricsPageTextColor { get; set; }
    [ObservableProperty] public partial Avalonia.Media.Color LyricsPageBackgroundColor { get; set; }

    [RelayCommand]
    private void ResetLyricsPageLook()
    {
        LyricsPageFont = DeviceFont;
        LyricsPageTextSize = 100;
        LyricsPageTextColor = Avalonia.Media.Color.Parse(LyricsPageLook.DefaultTextColor);
        LyricsPageBackgroundColor = Avalonia.Media.Color.Parse(LyricsPageLook.DefaultBackgroundColor);
    }

    private static Avalonia.Media.Color ParseColor(string? value, string fallback) =>
        Avalonia.Media.Color.Parse(LyricsPageLook.NormaliseColor(value) ?? fallback);

    private static string ColorText(Avalonia.Media.Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    public string RemotePasswordHint => HasRemotePassword ? Loc.T("Leave empty to keep the current password") : Loc.T("Needed for the remote control");

    public void Apply()
    {
        _settings.ProjectorScreen = ProjectorScreen.Index;
        _settings.ProjectorScreenKey = ProjectorScreen.Key;
        _settings.StageScreen = StageScreen.Index;
        _settings.StageScreenKey = StageScreen.Key;
        _settings.Output2Screen = Output2Screen.Index;
        _settings.Output2ScreenKey = Output2Screen.Key;
        _settings.Output2ThemeName = Output2Theme == SameAsProjector ? null : Output2Theme;
        _settings.Output2FollowsBlack = Output2FollowsBlack;
        _settings.NdiSendsOutput2 = NdiSendsOutput2;
        _settings.NdiTransparent = NdiTransparent;
        _settings.UiTheme = UiThemeChoice.Value;
        _settings.Language = string.IsNullOrEmpty(Language.Code) ? null : Language.Code;
        _settings.DefaultThemeName = DefaultThemeName;
        _settings.DefaultBibleThemeName = DefaultBibleThemeName == SameAsSongs ? null : DefaultBibleThemeName;
        _settings.ItemThemesOverrideDefault = ItemThemesOverrideDefault;
        _settings.DefaultBible = DefaultBible;
        _settings.MaxLinesPerSlide = (int)Math.Clamp(MaxLinesPerSlide ?? 8, 0, 40);
        _settings.MaxVersesPerSlide = (int)Math.Clamp(MaxVersesPerSlide ?? 2, 1, 20);
        _settings.ShowSongFooter = ShowSongFooter;
        _settings.SongFooterFirstSlideOnly = SongFooterFirstSlideOnly;
        _settings.CapitaliseFirstLetter = CapitaliseFirstLetter;
        _settings.OwnWords = string.Join('\n', OwnWords.Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        _settings.ChurchCcliNumber = ChurchCcliNumber.Trim();
        _settings.LogSongUsage = LogSongUsage;
        _settings.AutoBackup = AutoBackup;
        _settings.CheckForUpdates = CheckForUpdates;
        _settings.DefaultReportPeriod = DefaultReportPeriod.Period ?? Core.Reports.ReportPeriod.Last12Months;
        _settings.SongUsageKeepYears = (int)Math.Clamp(SongUsageKeepYears ?? 5, 1, 100);
        _settings.AutoBackupKeep = (int)Math.Clamp(AutoBackupKeep ?? AutomaticBackup.DefaultKeep, 1, AutomaticBackup.MaxKeep);
        _settings.AutoBackupFolder = string.IsNullOrWhiteSpace(AutoBackupFolder) ? null : AutoBackupFolder.Trim();
        _settings.HiddenLiveButtons = [.. LiveButtonChoices.Where(b => !b.IsShown).Select(b => b.Id)];
        _settings.NoticePosition = NoticePositionChoice.Value;
        _settings.FadeMilliseconds = FadeTime;
        _settings.MediaFadeOutMilliseconds = (int)Math.Clamp(MediaFadeOutMilliseconds ?? 1000, 0, 5000);
        var min = (double)Math.Clamp(MinFontSize ?? 24, 8, 200);
        var max = (double)Math.Clamp(MaxFontSize ?? 96, 8, 400);
        _settings.MinFontSize = Math.Min(min, max);
        _settings.MaxFontSize = Math.Max(min, max);
        double? bibleMin = BibleMinFontSize is { } bmin ? (double)Math.Clamp(bmin, 8, 200) : null;
        double? bibleMax = BibleMaxFontSize is { } bmax ? (double)Math.Clamp(bmax, 8, 400) : null;
        if (bibleMin is { } low && bibleMax is { } high && low > high)
        {
            (bibleMin, bibleMax) = (high, low);
        }

        _settings.BibleMinFontSize = bibleMin;
        _settings.BibleMaxFontSize = bibleMax;
        _settings.ClearLiveOnRemove = ClearLiveOnRemove;
        _settings.AdvanceToNextItem = AdvanceToNextItem;
        _settings.StageShowChords = StageShowChords;
        _settings.StageShowClock = StageShowClock;
        _settings.StageShowTimers = StageShowTimers;
        _settings.StageLayout = StageLayoutChoice.Value;
        _settings.StageTextPercent = StageText.Clamp((int)(StageTextPercent ?? 100));
        _settings.LogoPath = string.IsNullOrWhiteSpace(LogoPath) ? null : LogoPath;
        _settings.LogoSizePercent = (int)Math.Clamp(LogoSizePercent ?? 50, 5, 100);
        _settings.NdiEnabled = NdiEnabled;
        _settings.NdiName = string.IsNullOrWhiteSpace(NdiName) ? "Cantibeam" : NdiName.Trim();
        _settings.RemoteEnabled = RemoteEnabled;
        _settings.RemotePort = (int)Math.Clamp(RemotePort ?? 1111, 1024, 65535);
        _settings.RemoteControlPort = (int)Math.Clamp(RemoteControlPort ?? 1113, 1024, 65535);
        _settings.RemoteHttps = RemoteHttps;
        if (_settings.RemoteControlPort == _settings.RemotePort)
        {
            // The two need their own ports; the remote control moves to the next one.
            _settings.RemoteControlPort = _settings.RemotePort == 65535 ? 65534 : _settings.RemotePort + 1;
        }
        if (!string.IsNullOrEmpty(NewRemotePassword))
        {
            _settings.RemotePasswordHash = Core.Settings.RemotePassword.Hash(NewRemotePassword);
        }

        _settings.LyricsPageCustomHtml = string.IsNullOrWhiteSpace(LyricsPageCustomHtml) ? null : LyricsPageCustomHtml.Trim();
        _settings.LyricsPageShowTitle = LyricsPageShowTitle;
        _settings.LyricsPageShowChords = LyricsPageShowChords;
        _settings.LyricsPageShowPictures = LyricsPageShowPictures;
        _settings.LyricsPageIdleText = string.IsNullOrWhiteSpace(LyricsPageIdleText) ? null : LyricsPageIdleText.Trim();
        _settings.LyricsPageFont = LyricsPageFont == DeviceFont ? null : LyricsPageLook.NormaliseFont(LyricsPageFont);
        _settings.LyricsPageTextSize = (int)Math.Clamp(LyricsPageTextSize ?? 100, LyricsPageLook.MinTextSize, LyricsPageLook.MaxTextSize);
        _settings.LyricsPageTextColor = ColorText(LyricsPageTextColor);
        _settings.LyricsPageBackgroundColor = ColorText(LyricsPageBackgroundColor);
        _settings.McpEnabled = McpEnabled;
        _settings.ControlApiEnabled = ControlApiEnabled && !string.IsNullOrEmpty(ControlToken);
        _settings.ControlTokenValue = ControlToken;
        var standbyAddress = StandbyAddressUri(StandbyAddress)?.GetLeftPart(UriPartial.Authority);
        if (!string.Equals(standbyAddress, _settings.StandbyAddress, StringComparison.OrdinalIgnoreCase) || !_settings.StandbyEnabled)
        {
            // Another computer, or turned on again: its certificate is trusted at the first connection.
            _settings.StandbyCertificate = null;
        }

        _settings.StandbyAddress = standbyAddress;
        _settings.StandbyTokenValue = string.IsNullOrWhiteSpace(StandbyToken) ? null : StandbyToken.Trim();
        _settings.StandbyEnabled = StandbyEnabled && standbyAddress is not null && _settings.StandbyTokenValue is not null;
        _settings.StandbyTakeoverSeconds = (int)Math.Clamp(StandbyTakeoverSeconds ?? 5, 2, 60);
        _settings.StandbyMirror = StandbyMirror;
        _settings.StreamDeckEnabled = StreamDeckEnabled;
        _settings.StreamDeckBrightness = (int)Math.Clamp(StreamDeckBrightness ?? 70, 10, 100);
        _settings.StreamDeckKeys = [.. StreamDeckKeys.Select(k => k.ToKey().ToString())];
        _settings.Shortcuts = ShortcutRows.Select(r => (r.Action, Stored: ShortcutMap.Format(ShortcutMap.Parse(r.Gestures))))
            .Where(r => r.Stored != ShortcutMap.Format(ShortcutMap.Parse(r.Action.Default))).ToDictionary(r => r.Action.Id, r => r.Stored);
        if (!string.IsNullOrWhiteSpace(NewApiBibleKey))
        {
            _settings.ApiBibleKeyValue = NewApiBibleKey.Trim();
        }
        else if (_removeApiBibleKey)
        {
            _settings.ApiBibleKey = null;
        }

        _settings.OnlineBibles = [.. OnlineBibleRows.Where(r => r.IsChosen).Select(r => r.Info)];
        _settings.SoundDevice = string.IsNullOrEmpty(SoundDevice?.Device) ? null : SoundDevice.Device;
        _settings.Signals = [.. SignalRows.Select(r => r.ToSignal()).OfType<Signal>().DistinctBy(s => s.Name, StringComparer.OrdinalIgnoreCase).Select(s => s.ToString())];
        _settings.MidiOutputDevice = string.IsNullOrEmpty(MidiOutput?.Device) ? null : MidiOutput.Device;
        _settings.MidiEnabled = MidiEnabled;
        _settings.MidiDevice = string.IsNullOrEmpty(MidiDevice?.Device) ? null : MidiDevice.Device;
        _settings.MidiMappings = [.. MidiRows.Select(r => r.ToMapping()).OfType<MidiMapping>().Select(m => m.ToString())];
        _settings.McpPort = McpPortValue;
        _settings.McpTokenValue = McpToken;
        if (!string.IsNullOrWhiteSpace(NewAiApiKey))
        {
            _aiKeys[AiProviderChoice.Value.ToString()] = ApiKeyProtector.Protect(NewAiApiKey.Trim());
        }

        _settings.AiProvider = AiProviderChoice.Value;
        _settings.AiApiKeys = _aiKeys;
        _settings.AiModel = string.IsNullOrWhiteSpace(AiModel) ? null : AiModel.Trim();
        _settings.CaptionModel = string.IsNullOrWhiteSpace(CaptionModel) ? null : CaptionModel.Trim();
        _settings.VoskLibraryFolder = string.IsNullOrWhiteSpace(VoskLibraryFolder) ? null : VoskLibraryFolder.Trim();
        _settings.VoskModelFolder = string.IsNullOrWhiteSpace(VoskModelFolder) ? null : VoskModelFolder.Trim();
        _aiLightModels[_aiModelProvider] = AiLightModel;
        _settings.AiLightModels = _aiLightModels
            .Where(m => m.Key != AiProvider.None && !string.IsNullOrWhiteSpace(m.Value))
            .ToDictionary(m => m.Key.ToString(), m => m.Value.Trim(), StringComparer.Ordinal);
        _aiModels[_aiModelProvider] = AiModel;
        _settings.AiModels = _aiModels
            .Where(m => m.Key != AiProvider.None && !string.IsNullOrWhiteSpace(m.Value))
            .ToDictionary(m => m.Key.ToString(), m => m.Value.Trim(), StringComparer.Ordinal);
        _settings.AiBaseUrl = string.IsNullOrWhiteSpace(AiBaseUrl) ? null : AiBaseUrl.Trim();
        // Stored only when changed, so an improved default prompt in a later version reaches everyone else.
        var prompt = NormaliseNewlines(TranslationPrompt);
        _settings.TranslationPrompt = prompt.Length == 0 || prompt == NormaliseNewlines(LyricsTranslator.DefaultPrompt) ? null : prompt;
    }
}
