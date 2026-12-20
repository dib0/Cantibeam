namespace Cantibeam.Core.Settings;

/// <summary>A connected screen as the operating system reports it, in its current order.</summary>
public sealed record ScreenInfo(string? Name, int Width, int Height, bool IsPrimary)
{
    /// <summary>What identifies this screen between starts: its name and resolution, not its place in the list.</summary>
    public string Key => $"{(string.IsNullOrWhiteSpace(Name) ? "?" : Name.Trim())}|{Width}x{Height}";
}

/// <summary>
/// Finds a chosen screen again. Screens are numbered in the order Windows or Linux lists them, and that order
/// changes when a projector is plugged in later or another monitor is added, so the choice is kept by
/// <see cref="ScreenInfo.Key"/>; the number only serves settings from before keys were stored.
/// </summary>
public static class ScreenMatcher
{
    /// <summary>The choice of no screen at all.</summary>
    public const int None = -2;

    /// <summary>The choice of an NDI source on the network in place of a screen.</summary>
    public const int Ndi = -3;

    /// <summary>The index of the chosen screen now; null when it is not connected (or nothing was chosen).</summary>
    public static int? Find(IReadOnlyList<ScreenInfo> screens, string? key, int index)
    {
        ArgumentNullException.ThrowIfNull(screens);
        if (string.IsNullOrEmpty(key))
        {
            return index >= 0 && index < screens.Count ? index : null;
        }

        for (var i = 0; i < screens.Count; i++)
        {
            if (string.Equals(screens[i].Key, key, StringComparison.Ordinal))
            {
                return i;
            }
        }

        // The same monitor at another resolution is still that monitor, when its name tells it apart.
        var name = key[..key.LastIndexOf('|')];
        if (name != "?")
        {
            var sameName = Enumerable.Range(0, screens.Count).Where(i => string.Equals(screens[i].Key[..screens[i].Key.LastIndexOf('|')], name, StringComparison.Ordinal)).ToList();
            if (sameName.Count == 1)
            {
                return sameName[0];
            }
        }

        return null;
    }

    /// <summary>
    /// The screen for the projector: the chosen one, or when it is not connected (or the choice is
    /// Automatic) the first screen that is neither primary, nor the main window's, nor the stage screen.
    /// </summary>
    public static int? ForProjector(IReadOnlyList<ScreenInfo> screens, AppSettings settings, int? mainWindowScreen)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.ProjectorScreen is None or Ndi)
        {
            return null;
        }

        if (settings.ProjectorScreen >= 0 && Find(screens, settings.ProjectorScreenKey, settings.ProjectorScreen) is { } chosen)
        {
            return chosen;
        }

        var stage = ForStage(screens, settings);
        var output2 = ForOutput2(screens, settings);
        for (var i = 0; i < screens.Count; i++)
        {
            if (!screens[i].IsPrimary && i != mainWindowScreen && i != stage && i != output2)
            {
                return i;
            }
        }

        return null;
    }

    /// <summary>Whether a screen is chosen for the projector, the stage view or output 2. Automatic chooses none.</summary>
    public static bool IsOutput(IReadOnlyList<ScreenInfo> screens, AppSettings settings, int screen)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return screen == ForStage(screens, settings) || screen == ForOutput2(screens, settings)
            || (settings.ProjectorScreen >= 0 && Find(screens, settings.ProjectorScreenKey, settings.ProjectorScreen) == screen);
    }

    /// <summary>The stage screen, or null when there is none or it is not connected.</summary>
    public static int? ForStage(IReadOnlyList<ScreenInfo> screens, AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.StageScreen >= 0 ? Find(screens, settings.StageScreenKey, settings.StageScreen) : null;
    }

    /// <summary>The screen for output 2, or null when there is none or it is not connected.</summary>
    public static int? ForOutput2(IReadOnlyList<ScreenInfo> screens, AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.Output2Screen >= 0 ? Find(screens, settings.Output2ScreenKey, settings.Output2Screen) : null;
    }
}
