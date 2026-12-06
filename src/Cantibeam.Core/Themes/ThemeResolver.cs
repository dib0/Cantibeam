using Cantibeam.Core.Settings;

namespace Cantibeam.Core.Themes;

/// <summary>Picks the theme for a schedule item from item, song and default theme names.</summary>
public static class ThemeResolver
{
    /// <param name="themes">All known themes; names are matched case-insensitively.</param>
    /// <param name="settings">Supplies the song and Bible defaults and the override rule.</param>
    /// <param name="isBiblePassage">Use the Bible default instead of the song default.</param>
    /// <param name="itemThemeNames">Themes chosen for the item, most specific first (schedule item, then song).</param>
    public static Theme Resolve(IReadOnlyList<Theme> themes, AppSettings settings, bool isBiblePassage, params string?[] itemThemeNames)
    {
        ArgumentNullException.ThrowIfNull(themes);
        ArgumentNullException.ThrowIfNull(settings);

        var kindDefault = isBiblePassage && !string.IsNullOrWhiteSpace(settings.DefaultBibleThemeName)
            ? settings.DefaultBibleThemeName
            : settings.DefaultThemeName;
        string?[] defaults = [kindDefault, settings.DefaultThemeName];

        // Item themes come first only when allowed; they stay as a fallback if no default theme exists.
        IEnumerable<string?> candidates = settings.ItemThemesOverrideDefault
            ? [.. itemThemeNames, .. defaults]
            : [.. defaults, .. itemThemeNames];

        foreach (var name in candidates)
        {
            if (!string.IsNullOrWhiteSpace(name)
                && themes.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)) is { } theme)
            {
                return theme;
            }
        }

        return themes.Count > 0 ? themes[0] : Theme.Default;
    }
}
