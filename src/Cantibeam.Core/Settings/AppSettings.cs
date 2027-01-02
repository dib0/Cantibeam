using System.Text.Json.Serialization;

namespace Cantibeam.Core.Settings;

/// <summary>Where the notices scroll over the projector.</summary>
public enum NoticePosition
{
    Bottom,
    Middle,
    Top,
}

public enum UiTheme
{
    System,
    Light,
    Dark,
}

/// <summary>User preferences. Persisted as JSON in <see cref="Storage.AppPaths.SettingsFile"/>.</summary>
public sealed class AppSettings
{
    /// <summary>Bumped when stored settings need migrating; see <see cref="Migrate"/>.</summary>
    public int SettingsVersion { get; set; }

    public UiTheme UiTheme { get; set; } = UiTheme.Light;

    /// <summary>Interface language code (en, nl, de, fr, es); null follows the system.</summary>
    public string? Language { get; set; }

    /// <summary>Index of the screen used for projection; -1 picks the first non-primary screen, -2 none, -3 an NDI source instead.</summary>
    public int ProjectorScreen { get; set; } = -1;

    /// <summary>The projector screen's name and resolution (<see cref="ScreenInfo.Key"/>), which stay when the screen order changes.</summary>
    public string? ProjectorScreenKey { get; set; }

    /// <summary>Index of the screen used for the stage (confidence) view; -2 disables it, -3 makes it an NDI source.</summary>
    public int StageScreen { get; set; } = -2;

    /// <summary>The stage screen's name and resolution (<see cref="ScreenInfo.Key"/>).</summary>
    public string? StageScreenKey { get; set; }

    /// <summary>Index of the screen for output 2, a second audience screen with its own look; -2 disables it, -3 makes it an NDI source.</summary>
    public int Output2Screen { get; set; } = -2;

    /// <summary>The output 2 screen's name and resolution (<see cref="ScreenInfo.Key"/>).</summary>
    public string? Output2ScreenKey { get; set; }

    /// <summary>The theme output 2 shows every item with, such as Lower Third; null shows what the projector shows.</summary>
    public string? Output2ThemeName { get; set; }

    /// <summary>
    /// Whether Black screen and the logo also apply to output 2. Without it they only hide the text there, so a
    /// livestream keeps its camera picture behind a lower third.
    /// </summary>
    public bool Output2FollowsBlack { get; set; } = true;

    /// <summary>Default theme for songs and for anything without a more specific default.</summary>
    public string DefaultThemeName { get; set; } = "White on Black";

    /// <summary>Default theme for Bible passages; null or empty uses <see cref="DefaultThemeName"/>.</summary>
    public string? DefaultBibleThemeName { get; set; }

    /// <summary>
    /// When true, a theme chosen for a song or schedule item wins over the default theme. When false the
    /// default always applies, as in Quelea when "item themes can override the global theme" is off.
    /// </summary>
    public bool ItemThemesOverrideDefault { get; set; } = true;

    public string? DefaultBible { get; set; }

    /// <summary>The Bible shown beside the chosen one in passages; null for none.</summary>
    public string? SecondBible { get; set; }

    /// <summary>The sound input the service is recorded from; null for the default one.</summary>
    public string? RecordingDevice { get; set; }

    /// <summary>Where recordings go; null for a folder in the user's music.</summary>
    public string? RecordingFolder { get; set; }

    /// <summary>The third and fourth Bible shown with a passage, by name.</summary>
    public List<string> MoreBibles { get; set; } = [];

    /// <summary>The church's key for API.Bible as stored, protected; use <see cref="ApiBibleKeyValue"/>.</summary>
    public string? ApiBibleKey { get; set; }

    [JsonIgnore]
    public string? ApiBibleKeyValue
    {
        get => Security.ApiKeyProtector.Unprotect(ApiBibleKey);
        set => ApiBibleKey = string.IsNullOrEmpty(value) ? null : Security.ApiKeyProtector.Protect(value);
    }

    /// <summary>The Bibles of API.Bible to offer in the Bible panel.</summary>
    public List<Bible.OnlineBibleInfo> OnlineBibles { get; set; } = [];

    public int MaxLinesPerSlide { get; set; } = 8;

    public int MaxVersesPerSlide { get; set; } = 2;

    public bool ShowSongFooter { get; set; } = true;

    /// <summary>Shows the song title, author and copyright on the first slide of a song only.</summary>
    public bool SongFooterFirstSlideOnly { get; set; }

    public bool CapitaliseFirstLetter { get; set; }

    /// <summary>
    /// The church's own words for the check of capitals and spelling in the song editor, one per line, added to
    /// the standard list; see <see cref="Lyrics.WordList"/> for how they are written.
    /// </summary>
    public string OwnWords { get; set; } = string.Empty;

    public string ChurchCcliNumber { get; set; } = string.Empty;

    /// <summary>Note each song when it goes live, for CCLI reporting (Reports > Song usage).</summary>
    public bool LogSongUsage { get; set; } = true;

    /// <summary>The period a report shows when it opens.</summary>
    public Reports.ReportPeriod DefaultReportPeriod { get; set; } = Reports.ReportPeriod.Last12Months;

    /// <summary>How many years the song usage log is kept; older uses are deleted at startup.</summary>
    public int SongUsageKeepYears { get; set; } = 5;

    /// <summary>Ask GitHub for a newer Cantibeam release each time Cantibeam starts.</summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>Make a backup of the library each time Cantibeam starts.</summary>
    public bool AutoBackup { get; set; } = true;

    /// <summary>How many automatic backups to keep; older ones are deleted.</summary>
    public int AutoBackupKeep { get; set; } = 10;

    /// <summary>Folder for automatic backups; null uses the backups folder in the data folder.</summary>
    public string? AutoBackupFolder { get; set; }

    /// <summary>The height of the preview picture in the main window; 0 is the full width of its panel.</summary>
    public double PreviewPictureHeight { get; set; }

    /// <summary>The height of the live picture in the main window; 0 is the full width of its panel.</summary>
    public double LivePictureHeight { get; set; }

    /// <summary>Whether the notes of a slide are open over the preview and live pictures; otherwise a small button shows there are some.</summary>
    public bool ShowSlideNotes { get; set; } = true;

    /// <summary>The buttons above the live picture that are left out, by id.</summary>
    public List<string> HiddenLiveButtons { get; set; } = [];

    /// <summary>Where the notices scroll over the projector.</summary>
    public NoticePosition NoticePosition { get; set; } = NoticePosition.Bottom;

    /// <summary>Fade duration in milliseconds when changing slides; 0 disables.</summary>
    public int FadeMilliseconds { get; set; } = 300;

    /// <summary>How long video and audio fade out when they stop (another item goes live, or Clear), in milliseconds.</summary>
    public int MediaFadeOutMilliseconds { get; set; } = 1000;

    /// <summary>Minimum and maximum font sizes used when auto-fitting lyrics, in points at 1080p.</summary>
    public double MinFontSize { get; set; } = 24;

    public double MaxFontSize { get; set; } = 96;

    /// <summary>The smallest font size of Bible passages; null uses <see cref="MinFontSize"/>.</summary>
    public double? BibleMinFontSize { get; set; }

    /// <summary>The largest font size of Bible passages; null uses <see cref="MaxFontSize"/>.</summary>
    public double? BibleMaxFontSize { get; set; }

    /// <summary>Clear the live screen when the live item is removed from the schedule.</summary>
    public bool ClearLiveOnRemove { get; set; } = true;

    /// <summary>Go to the next schedule item after the last slide of the current one.</summary>
    public bool AdvanceToNextItem { get; set; } = true;

    /// <summary>Show chords above the lyrics on the stage view.</summary>
    public bool StageShowChords { get; set; } = true;

    /// <summary>Show the time of day on the stage view.</summary>
    public bool StageShowClock { get; set; } = true;

    /// <summary>Show how long the live item and the service have been going on the stage view.</summary>
    public bool StageShowTimers { get; set; } = true;

    /// <summary>What the stage view shows: the lyrics with the next line or slide, the projector picture, or only the time.</summary>
    public StageLayout StageLayout { get; set; } = StageLayout.Lyrics;

    /// <summary>How large the stage view's text is, from 100 to 200%: larger for musicians further away.</summary>
    public int StageTextPercent { get; set; } = 100;

    /// <summary>Serve the lyrics page and the remote control on the local network.</summary>
    /// <summary>Picture shown full screen by the logo button, instead of the live content.</summary>
    public string? LogoPath { get; set; }

    /// <summary>Size of the logo as a percentage of the screen height (and at most of its width).</summary>
    public int LogoSizePercent { get; set; } = 50;

    /// <summary>Send the projector picture over the network as an NDI source.</summary>
    public bool NdiEnabled { get; set; }

    public string NdiName { get; set; } = "Cantibeam";

    /// <summary>Send the picture of output 2, with its own look, over NDI instead of the projector's.</summary>
    public bool NdiSendsOutput2 { get; set; }

    /// <summary>Send the text on a transparent background over NDI, to lay over a camera picture without a green key.</summary>
    public bool NdiTransparent { get; set; }

    /// <summary>The sound device for video, audio and music, as VLC names it; null for the system's own choice.</summary>
    public string? SoundDevice { get; set; }

    /// <summary>The lists of background music.</summary>
    public List<MusicList> MusicLists { get; set; } = [];

    /// <summary>How loud the background music plays, from 0 to 100.</summary>
    public int MusicVolume { get; set; } = 60;

    /// <summary>Messages to lights, OBS and other programs, as <see cref="Signal"/> strings.</summary>
    public List<string> Signals { get; set; } = [];

    /// <summary>The MIDI output signals go to, by name; null or empty for the first one found.</summary>
    public string? MidiOutputDevice { get; set; }

    /// <summary>Application ID of the last Planning Center token used for importing (the secret is never stored).</summary>
    public string? PlanningCenterApplicationId { get; set; }

    public bool RemoteEnabled { get; set; }

    /// <summary>The lyrics page's port.</summary>
    public int RemotePort { get; set; } = 1111;

    /// <summary>The remote control's own port (another web origin than the lyrics page).</summary>
    public int RemoteControlPort { get; set; } = 1113;

    /// <summary>Serves the remote control over HTTPS with a certificate Cantibeam makes (phones warn about it once).</summary>
    public bool RemoteHttps { get; set; } = true;

    /// <summary>The remote control password, hashed by <see cref="RemotePassword"/>; null leaves only the lyrics page.</summary>
    public string? RemotePasswordHash { get; set; }

    /// <summary>
    /// HTML added to the end of the lyrics page body, such as a statistics script or a church notice.
    /// It is the church's own content: it may load scripts from other sites.
    /// </summary>
    public string? LyricsPageCustomHtml { get; set; }

    /// <summary>Show the song or item title at the top of the lyrics page.</summary>
    public bool LyricsPageShowTitle { get; set; } = true;

    /// <summary>
    /// Offer the Chords check box on the lyrics page. Without it the page never shows chords, so a song is always
    /// shown with its translation under each line.
    /// </summary>
    public bool LyricsPageShowChords { get; set; } = true;

    /// <summary>Show live pictures and slides of presentations on the lyrics page.</summary>
    public bool LyricsPageShowPictures { get; set; } = true;

    /// <summary>Text the lyrics page shows while nothing is live (before the service, after Clear); null shows nothing.</summary>
    public string? LyricsPageIdleText { get; set; }

    /// <summary>The lyrics page's font; null uses the phone's own font. See <see cref="LyricsPageLook"/>.</summary>
    public string? LyricsPageFont { get; set; }

    /// <summary>The lyrics page's text size as a percentage of the normal size.</summary>
    public int LyricsPageTextSize { get; set; } = 100;

    /// <summary>The lyrics page's text colour, #RRGGBB.</summary>
    public string LyricsPageTextColor { get; set; } = LyricsPageLook.DefaultTextColor;

    /// <summary>The lyrics page's background colour, #RRGGBB.</summary>
    public string LyricsPageBackgroundColor { get; set; } = LyricsPageLook.DefaultBackgroundColor;

    /// <summary>Let AI assistants on this computer (Claude Code, Codex, ...) build schedules over MCP.</summary>
    public bool McpEnabled { get; set; }

    public int McpPort { get; set; } = 1112;

    /// <summary>
    /// The token assistants must send, as stored: protected by <see cref="Security.ApiKeyProtector"/> (encrypted
    /// with DPAPI on Windows). Use <see cref="McpTokenValue"/> to read or set the token itself.
    /// </summary>
    public string? McpToken { get; set; }

    /// <summary>The token assistants must send, or null when there is none or it cannot be decrypted.</summary>
    [JsonIgnore]
    public string? McpTokenValue
    {
        get => Security.ApiKeyProtector.Unprotect(McpToken);
        set => McpToken = string.IsNullOrEmpty(value) ? null : Security.ApiKeyProtector.Protect(value);
    }

    /// <summary>
    /// Let a Stream Deck plugin, Bitfocus Companion or another tool control the live screen with a token, on the
    /// remote control's port (<c>/api/v1/state</c> and <c>/api/v1/command</c>).
    /// </summary>
    public bool ControlApiEnabled { get; set; }

    /// <summary>The control token as stored, protected like <see cref="McpToken"/>; use <see cref="ControlTokenValue"/>.</summary>
    public string? ControlToken { get; set; }

    /// <summary>The token control tools must send, or null when there is none or it cannot be decrypted.</summary>
    [JsonIgnore]
    public string? ControlTokenValue
    {
        get => Security.ApiKeyProtector.Unprotect(ControlToken);
        set => ControlToken = string.IsNullOrEmpty(value) ? null : Security.ApiKeyProtector.Protect(value);
    }

    /// <summary>
    /// This computer is a standby: it follows the live screen of the Cantibeam at <see cref="StandbyAddress"/> through
    /// its control API and takes over the projector when that one stops answering.
    /// </summary>
    public bool StandbyEnabled { get; set; }

    /// <summary>The main computer's remote control address, such as https://192.168.1.20:1113.</summary>
    public string? StandbyAddress { get; set; }

    /// <summary>The main computer's control token as stored, protected; use <see cref="StandbyTokenValue"/>.</summary>
    public string? StandbyToken { get; set; }

    [JsonIgnore]
    public string? StandbyTokenValue
    {
        get => Security.ApiKeyProtector.Unprotect(StandbyToken);
        set => StandbyToken = string.IsNullOrEmpty(value) ? null : Security.ApiKeyProtector.Protect(value);
    }

    /// <summary>
    /// The main computer's certificate (SHA-256, hex), trusted at the first connection; another certificate is refused.
    /// Cleared when the address changes.
    /// </summary>
    public string? StandbyCertificate { get; set; }

    /// <summary>After how many seconds without an answer from the main computer this one takes over (2 to 60).</summary>
    public int StandbyTakeoverSeconds { get; set; } = 5;

    /// <summary>Show the main computer's live screen here all the time, not only after taking over (for a video switcher).</summary>
    public bool StandbyMirror { get; set; }

    /// <summary>Use a Stream Deck plugged into this computer directly, without the Elgato software.</summary>
    public bool StreamDeckEnabled { get; set; }

    /// <summary>The Stream Deck's brightness, from 10 to 100%.</summary>
    public int StreamDeckBrightness { get; set; } = 70;

    /// <summary>What each key does, as <see cref="StreamDeckKey"/> strings; keys not listed keep the default layout.</summary>
    public List<string> StreamDeckKeys { get; set; } = [];

    /// <summary>Whether a MIDI device (a pad, keyboard or foot controller) runs actions.</summary>
    public bool MidiEnabled { get; set; }

    /// <summary>The MIDI input by name; null or empty for the first one found.</summary>
    public string? MidiDevice { get; set; }

    /// <summary>Which note or controller runs which action, as <see cref="MidiMapping"/> strings.</summary>
    public List<string> MidiMappings { get; set; } = [];

    /// <summary>
    /// Keyboard shortcuts changed in Options, by action: one or more gestures such as "Ctrl+B" separated by "; ",
    /// or empty for none. Actions not listed keep their default shortcut.
    /// </summary>
    public Dictionary<string, string> Shortcuts { get; set; } = [];

    /// <summary>The AI service for translating, detecting sections, reading songs and building schedules; None turns those off.</summary>
    public AiProvider AiProvider { get; set; }

    /// <summary>The model to ask; null or empty uses the provider's default.</summary>
    public string? AiModel { get; set; }

    /// <summary>The model last chosen for each provider, so switching services (or turning AI off) loses none.</summary>
    public Dictionary<string, string> AiModels { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The optional lighter model for each provider, used for small tasks that are asked often (see
    /// <see cref="AiConfig.LightModel"/>); a provider without one uses its ordinary model.
    /// </summary>
    public Dictionary<string, string> AiLightModels { get; set; } = new(StringComparer.Ordinal);

    /// <summary>The speech recognition model for live captions; null for the AI service's default.</summary>
    public string? CaptionModel { get; set; }

    /// <summary>
    /// The folder with the Vosk speech recognition library, for following the singing; null when that is not set up.
    /// Cantibeam does not come with it.
    /// </summary>
    public string? VoskLibraryFolder { get; set; }

    /// <summary>The folder with the Vosk speech model of the language that is sung.</summary>
    public string? VoskModelFolder { get; set; }

    /// <summary>Address of an OpenAI-compatible server, for <see cref="AiProvider.Custom"/>.</summary>
    public string? AiBaseUrl { get; set; }

    /// <summary>API keys by provider name, protected by <see cref="Security.ApiKeyProtector"/>; kept per provider so switching loses none.</summary>
    public Dictionary<string, string> AiApiKeys { get; set; } = new(StringComparer.Ordinal);

    /// <summary>The instructions sent with lyrics to translate; null uses <see cref="Ai.LyricsTranslator.DefaultPrompt"/>.</summary>
    public string? TranslationPrompt { get; set; }

    /// <summary>How to reach the AI service, or null when none is set up completely.</summary>
    public AiConfig? ToAiConfig()
    {
        var provider = AiProvider;
        if (provider == AiProvider.None)
        {
            return null;
        }

        var key = AiApiKeys.TryGetValue(provider.ToString(), out var stored) ? Security.ApiKeyProtector.Unprotect(stored) : null;
        if (AiProviders.NeedsKey(provider) && string.IsNullOrEmpty(key))
        {
            return null;
        }

        Uri? baseUrl = null;
        if (provider == AiProvider.Custom
            && (!Uri.TryCreate(AiBaseUrl, UriKind.Absolute, out baseUrl) || string.IsNullOrWhiteSpace(AiModel)))
        {
            return null;
        }

        return new AiConfig(provider, key, AiModel?.Trim() ?? string.Empty, baseUrl)
        {
            LightModel = AiLightModels.TryGetValue(provider.ToString(), out var light) ? light : null,
        };
    }

    public string? LastScheduleDirectory { get; set; }

    /// <summary>The address of the Cantibeam Portal this app is linked to (such as https://portal.cantibeam.com/), or null.</summary>
    public string? PortalAddress { get; set; }

    /// <summary>
    /// The portal's refresh token, as stored: protected by <see cref="Security.ApiKeyProtector"/>. Use
    /// <see cref="PortalTokenValue"/> to read or set the token itself. Null when the app is not linked.
    /// </summary>
    public string? PortalToken { get; set; }

    /// <summary>The portal's refresh token, or null when there is none or it cannot be decrypted (then the app links again).</summary>
    [JsonIgnore]
    public string? PortalTokenValue
    {
        get => Security.ApiKeyProtector.Unprotect(PortalToken);
        set => PortalToken = string.IsNullOrEmpty(value) ? null : Security.ApiKeyProtector.Protect(value);
    }

    /// <summary>Where schedules from the portal are saved; null for <see cref="DefaultPortalDownloadFolder"/>.</summary>
    public string? PortalDownloadFolder { get; set; }

    /// <summary>The schedule files that were opened from the portal, newest last, so changes can be saved back to it.</summary>
    public List<PortalScheduleLink> PortalSchedules { get; set; } = [];

    /// <summary>
    /// The standard folder for schedules from the portal: Documents\Cantibeam. Linux may have no documents folder
    /// (no home directory set), so the home folder, and failing that the temp folder, stand in: never a relative path.
    /// </summary>
    public static string DefaultPortalDownloadFolder
    {
        get
        {
            var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (string.IsNullOrEmpty(documents))
            {
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                documents = string.IsNullOrEmpty(home) ? Path.GetTempPath() : Path.Combine(home, "Documents");
            }

            return Path.Combine(documents, "Cantibeam");
        }
    }

    /// <summary>The folder schedules from the portal are saved in now.</summary>
    [JsonIgnore]
    public string PortalDownloadFolderOrDefault =>
        string.IsNullOrWhiteSpace(PortalDownloadFolder) ? DefaultPortalDownloadFolder : PortalDownloadFolder;

    public bool QueleaImportOffered { get; set; }

    public const int CurrentVersion = 3;

    /// <summary>Upgrades settings written by an older version. Returns true when anything changed.</summary>
    public bool Migrate()
    {
        if (SettingsVersion >= CurrentVersion)
        {
            return false;
        }

        // Version 2: the light theme became the default; "follow system" made the UI too dark for many users.
        if (SettingsVersion < 2 && UiTheme == UiTheme.System)
        {
            UiTheme = UiTheme.Light;
        }

        // Version 3: the MCP token is no longer kept in plain text.
        if (SettingsVersion < 3 && !string.IsNullOrEmpty(McpToken) && Security.ApiKeyProtector.Unprotect(McpToken) is null)
        {
            McpTokenValue = McpToken;
        }

        SettingsVersion = CurrentVersion;
        return true;
    }

    public Schedules.SlideOptions ToSlideOptions() => new()
    {
        MaxLinesPerSlide = MaxLinesPerSlide,
        MaxVersesPerSlide = MaxVersesPerSlide,
        ShowSongFooter = ShowSongFooter,
        SongFooterFirstSlideOnly = SongFooterFirstSlideOnly,
        ChurchCcliNumber = ChurchCcliNumber,
        CapitaliseFirstLetter = CapitaliseFirstLetter,
        BibleMinFontSize = BibleMinFontSize,
        BibleMaxFontSize = BibleMaxFontSize,
    };
}

/// <summary>A local schedule file that came from the portal: which schedule it is there, and the version it was.</summary>
public sealed class PortalScheduleLink
{
    public string Path { get; set; } = string.Empty;

    public Guid Id { get; set; }

    public int Version { get; set; }

    public string Title { get; set; } = string.Empty;

    public DateOnly Date { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;
