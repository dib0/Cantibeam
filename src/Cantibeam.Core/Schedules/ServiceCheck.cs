using Cantibeam.Core.Settings;
using Cantibeam.Core.Themes;

namespace Cantibeam.Core.Schedules;

/// <summary>How serious a finding of the pre-service check is.</summary>
public enum CheckLevel
{
    /// <summary>Will go wrong during the service, such as a missing file or no projector.</summary>
    Error,

    /// <summary>Worth a look, but the service can go on, such as an unsaved schedule.</summary>
    Warning,
}

/// <summary>One thing the pre-service check found; <see cref="Item"/> is the schedule item it is about, if any.</summary>
public sealed record CheckFinding(CheckLevel Level, string Message, ScheduleItem? Item = null);

/// <summary>What the pre-service check looks at.</summary>
public sealed record ServiceCheckInput
{
    public required IReadOnlyList<ScheduleItem> Items { get; init; }

    public required AppSettings Settings { get; init; }

    /// <summary>The screens connected now, in the order the system lists them.</summary>
    public required IReadOnlyList<ScreenInfo> Screens { get; init; }

    /// <summary>The screen the main window is on, so the projector is not expected there.</summary>
    public int? MainWindowScreen { get; init; }

    /// <summary>Why video and audio cannot play, or null when they can.</summary>
    public string? MediaUnavailable { get; init; }

    /// <summary>Why an NDI source that is wanted is not sent; null when all is well.</summary>
    public string? NdiProblem { get; init; }

    /// <summary>Whether the schedule has changes that are not saved.</summary>
    public bool IsModified { get; init; }

    /// <summary>The theme an item is shown with; its background picture or video must be there too.</summary>
    public Func<ScheduleItem, Theme?>? ThemeOf { get; init; }
}

/// <summary>
/// Looks over a schedule and the screens before a service: files that are gone, presentations that failed,
/// video that cannot play, items without slides, theme backgrounds that are missing, and a projector or stage
/// screen that is not connected. Pure: the program gathers the input, so this can be tested without screens.
/// </summary>
public static class ServiceCheck
{
    public static IReadOnlyList<CheckFinding> Run(ServiceCheckInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var findings = new List<CheckFinding>();
        CheckScreens(input, findings);
        if (input.Items.Count == 0)
        {
            findings.Add(new(CheckLevel.Warning, CoreText.T("The schedule is empty.")));
        }

        var options = input.Settings.ToSlideOptions() with { ScheduleItems = input.Items };
        var backgrounds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in input.Items)
        {
            CheckItem(input, item, options, backgrounds, findings);
        }

        if (input.IsModified && input.Items.Count > 0)
        {
            findings.Add(new(CheckLevel.Warning, CoreText.T("The schedule has changes that are not saved.")));
        }

        // Errors first, each group in schedule order.
        return [.. findings.Where(f => f.Level == CheckLevel.Error), .. findings.Where(f => f.Level == CheckLevel.Warning)];
    }

    private static void CheckScreens(ServiceCheckInput input, List<CheckFinding> findings)
    {
        var settings = input.Settings;
        if (input.NdiProblem is { } ndi)
        {
            findings.Add(new(settings.ProjectorScreen == ScreenMatcher.Ndi ? CheckLevel.Error : CheckLevel.Warning, ndi));
        }

        if (settings.ProjectorScreen == ScreenMatcher.Ndi)
        {
            // No screen to look for.
        }
        else if (settings.ProjectorScreen == ScreenMatcher.None)
        {
            if (!settings.NdiEnabled)
            {
                findings.Add(new(CheckLevel.Warning, CoreText.T("The projector screen is set to None, so nothing is projected. Choose a screen in Tools > Options > Display.")));
            }
        }
        else if (ScreenMatcher.ForProjector(input.Screens, settings, input.MainWindowScreen) is not { } projector)
        {
            findings.Add(new(CheckLevel.Error, input.Screens.Count <= 1
                ? CoreText.T("No projector is connected: only one screen was found. The projector window would open as a normal window on this screen.")
                : CoreText.T("No screen is free for the projector. Check the projector screen in Tools > Options > Display.")));
        }
        else if (settings.ProjectorScreen >= 0 && ScreenMatcher.Find(input.Screens, settings.ProjectorScreenKey, settings.ProjectorScreen) is null)
        {
            findings.Add(new(CheckLevel.Warning, CoreText.F("The chosen projector screen is not connected; the projector would open on {0}.", Describe(input.Screens[projector]))));
        }

        if (settings.StageScreen >= 0 && ScreenMatcher.ForStage(input.Screens, settings) is null)
        {
            findings.Add(new(CheckLevel.Warning, CoreText.T("The stage view screen is not connected, so the stage view will not open.")));
        }

        if (settings.Output2Screen >= 0 && ScreenMatcher.ForOutput2(input.Screens, settings) is null)
        {
            findings.Add(new(CheckLevel.Warning, CoreText.T("The screen for output 2 is not connected, so output 2 will not open.")));
        }
    }

    private static string Describe(ScreenInfo screen) =>
        $"{(string.IsNullOrWhiteSpace(screen.Name) ? CoreText.T("a screen") : screen.Name.Trim())} ({screen.Width} x {screen.Height})";

    private static void CheckItem(ServiceCheckInput input, ScheduleItem item, SlideOptions options, HashSet<string> backgrounds, List<CheckFinding> findings)
    {
        var missing = item.Files.FirstOrDefault(f => !File.Exists(f));
        if (missing is not null)
        {
            findings.Add(new(CheckLevel.Error, CoreText.F("{0}: the file {1} was not found.", item.Title, Path.GetFileName(missing)), item));
            return;
        }

        if (item.Problem is { } problem)
        {
            findings.Add(new(CheckLevel.Error, $"{item.Title}: {problem}", item));
            return;
        }

        if (item is VideoItem or AudioItem or WebItem { IsStreamed: true } && input.MediaUnavailable is { } reason)
        {
            findings.Add(new(CheckLevel.Error, $"{item.Title}: {reason}", item));
            return;
        }

        if (item is WebItem { IsStreamed: false } && input.Settings.ProjectorScreen is ScreenMatcher.Ndi or ScreenMatcher.None)
        {
            findings.Add(new(CheckLevel.Error, CoreText.F("{0}: a web page can only be shown on a projector screen, not over NDI.", item.Title), item));
        }

        IReadOnlyList<Slide> slides;
        try
        {
            slides = item.BuildSlides(options);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException or FormatException)
        {
            findings.Add(new(CheckLevel.Error, CoreText.F("{0}: the slides could not be made ({1}).", item.Title, ex.Message), item));
            return;
        }

        if (slides.Count == 0 || (item is SongItem && slides.All(s => s.Lines.Count == 0 && s.ImagePath is null)))
        {
            findings.Add(new(CheckLevel.Warning, CoreText.F("{0}: has nothing to show.", item.Title), item));
        }

        if (input.ThemeOf?.Invoke(item) is { BackgroundKind: not BackgroundKind.Color, BackgroundPath: { Length: > 0 } background } theme
            && !File.Exists(background) && backgrounds.Add(background))
        {
            findings.Add(new(CheckLevel.Warning, CoreText.F("The background of the theme {0} was not found: {1}. A black background is shown instead.", theme.Name, Path.GetFileName(background)), item));
        }
    }
}
