using Cantibeam.Core;
using System.Globalization;
using Cantibeam.Core.Settings;
using Cantibeam.Core.Storage;
using Cantibeam.Core.Themes;

namespace Cantibeam.Import.Quelea;

public sealed record QueleaImportOptions
{
    public bool Songs { get; init; } = true;
    public bool Themes { get; init; } = true;
    public bool Bibles { get; init; } = true;
    public bool Media { get; init; } = true;
    public bool Settings { get; init; } = true;
}

public sealed record QueleaImportProgress(string Stage, int Done, int Total);

public sealed record QueleaImportResult
{
    public int Songs { get; init; }
    public int Themes { get; init; }
    public int Bibles { get; init; }
    public int MediaFiles { get; init; }
    public bool SettingsImported { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];

    public override string ToString() =>
        CoreText.F("{0} songs, {1} themes, {2} Bibles, {3} media files", Songs, Themes, Bibles, MediaFiles) + (SettingsImported ? CoreText.T(", settings") : string.Empty);
}

/// <summary>
/// Imports songs, themes, Bibles, media and settings from a Quelea installation. Quelea's files
/// are only read, never modified. Running it again updates earlier imports instead of duplicating.
/// </summary>
public sealed class QueleaImporter(SongRepository repository, AppPaths paths)
{
    public const string SourceName = "quelea";

    public async Task<QueleaImportResult> ImportAsync(
        QueleaInstallation installation,
        QueleaImportOptions options,
        AppSettings? settings,
        IProgress<QueleaImportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(installation);
        ArgumentNullException.ThrowIfNull(options);
        var warnings = new List<string>();
        var result = new QueleaImportResult();
        var mediaMap = new Dictionary<string, string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        if (options.Media)
        {
            progress?.Report(new(CoreText.T("Copying images and videos"), 0, 0));
            var copied = 0;
            copied += await CopyDirectoryAsync(installation.ImagesDirectory, paths.ImagesDirectory, mediaMap, warnings, cancellationToken).ConfigureAwait(false);
            copied += await CopyDirectoryAsync(installation.VideosDirectory, paths.VideosDirectory, mediaMap, warnings, cancellationToken).ConfigureAwait(false);
            result = result with { MediaFiles = copied };
        }

        if (options.Bibles)
        {
            progress?.Report(new(CoreText.T("Copying Bibles"), 0, 0));
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            var count = await CopyDirectoryAsync(installation.BiblesDirectory, paths.BiblesDirectory, map, warnings, cancellationToken, "*.xml").ConfigureAwait(false);
            result = result with { Bibles = count };
        }

        QueleaDatabaseContent? content = null;
        if ((options.Songs || options.Themes) && installation.DatabaseBasePath is { } dbPath)
        {
            progress?.Report(new(CoreText.T("Reading the Quelea song database"), 0, 0));
            content = await QueleaDatabaseReader.ReadAsync(dbPath, cancellationToken).ConfigureAwait(false);
            warnings.AddRange(content.Warnings);
        }
        else if (options.Songs)
        {
            warnings.Add(CoreText.T("No Quelea song database was found."));
        }

        if (options.Themes)
        {
            var themes = new List<Theme>();
            if (content is not null)
            {
                themes.AddRange(content.Themes);
            }

            if (Directory.Exists(installation.ThemesDirectory))
            {
                foreach (var file in Directory.EnumerateFiles(installation.ThemesDirectory, "*.th").Order(StringComparer.Ordinal))
                {
                    var info = new FileInfo(file);
                    if (info.Length > 64 * 1024)
                    {
                        warnings.Add($"Skipped oversized theme file {info.Name}.");
                        continue;
                    }

                    var text = await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false);
                    themes.Add(QueleaThemeFormat.Parse(text));
                }
            }

            var imported = 0;
            foreach (var theme in themes.DistinctBy(t => t.Name, StringComparer.OrdinalIgnoreCase))
            {
                await repository.SaveThemeAsync(RemapMedia(theme, mediaMap), cancellationToken).ConfigureAwait(false);
                imported++;
            }

            result = result with { Themes = imported };
        }

        if (options.Songs && content is not null)
        {
            var total = content.Songs.Count;
            var songProgress = new Progress<int>(n => progress?.Report(new(CoreText.T("Importing songs"), n, total)));
            var count = await repository.ImportAsync(
                content.Songs.Select(s => (s.Song, SourceName, $"{installation.Home}|{s.SourceId}")),
                songProgress,
                cancellationToken).ConfigureAwait(false);
            result = result with { Songs = count };
        }

        if (options.Settings && settings is not null && File.Exists(installation.PropertiesFile))
        {
            var text = await File.ReadAllTextAsync(installation.PropertiesFile, cancellationToken).ConfigureAwait(false);
            var properties = JavaProperties.Parse(text);
            ApplySettings(properties, settings);
            await ImportGlobalThemesAsync(properties, installation, settings, mediaMap, warnings, cancellationToken).ConfigureAwait(false);
            result = result with { SettingsImported = true };
        }

        progress?.Report(new(CoreText.T("Done"), 1, 1));
        return result with { Warnings = warnings };
    }

    internal static void ApplySettings(IReadOnlyDictionary<string, string> p, AppSettings settings)
    {
        if (p.TryGetValue("church.ccli.num", out var ccli) && !string.IsNullOrWhiteSpace(ccli))
        {
            settings.ChurchCcliNumber = ccli.Trim();
        }

        if (p.TryGetValue("capital.first", out var cap) && bool.TryParse(cap, out var capital))
        {
            settings.CapitaliseFirstLetter = capital;
        }

        if (p.TryGetValue("max.bible.verses", out var verses) && int.TryParse(verses, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) && v is > 0 and < 100)
        {
            settings.MaxVersesPerSlide = v;
        }

        if (p.TryGetValue("max.font.size", out var max) && double.TryParse(max, NumberStyles.Float, CultureInfo.InvariantCulture, out var m) && m is > 8 and < 1000)
        {
            settings.MaxFontSize = m;
        }

        if (p.TryGetValue("projector.screen", out var screen) && int.TryParse(screen, NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) && s >= -1 && s < 16)
        {
            settings.ProjectorScreen = s;
        }

        if (p.TryGetValue("stage.screen", out var stage) && int.TryParse(stage, NumberStyles.Integer, CultureInfo.InvariantCulture, out var st) && st >= -1 && st < 16)
        {
            settings.StageScreen = st < 0 ? -2 : st;
        }

        if (p.TryGetValue("default.bible", out var bible) && !string.IsNullOrWhiteSpace(bible))
        {
            settings.DefaultBible = bible.Trim();
        }

        if (p.TryGetValue("show.small.song.text", out var small) && bool.TryParse(small, out var showSmall))
        {
            settings.ShowSongFooter = showSmall;
        }

        if (p.TryGetValue("use.fade", out var fade) && bool.TryParse(fade, out var useFade) && !useFade)
        {
            settings.FadeMilliseconds = 0;
        }
    }

    /// <summary>
    /// Brings over Quelea's global song and Bible themes ("global.song.theme.file" and
    /// "global.bible.theme.file", absolute paths of .th files) as Cantibeam's defaults, and its rule
    /// for whether a song's own theme may override them ("item.theme.override", default false).
    /// </summary>
    private async Task ImportGlobalThemesAsync(
        Dictionary<string, string> properties,
        QueleaInstallation installation,
        AppSettings settings,
        Dictionary<string, string> mediaMap,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        var song = await ReadGlobalThemeAsync(properties, "global.song.theme.file", installation, warnings, cancellationToken).ConfigureAwait(false);
        var bible = await ReadGlobalThemeAsync(properties, "global.bible.theme.file", installation, warnings, cancellationToken).ConfigureAwait(false);

        // Saved after the other themes, so a same-named theme from the database cannot replace the global one.
        if (song is not null)
        {
            await repository.SaveThemeAsync(RemapMedia(song, mediaMap), cancellationToken).ConfigureAwait(false);
            settings.DefaultThemeName = song.Name;
        }

        if (bible is not null)
        {
            await repository.SaveThemeAsync(RemapMedia(bible, mediaMap), cancellationToken).ConfigureAwait(false);
            settings.DefaultBibleThemeName = bible.Name;
        }

        // Without a global song theme, Quelea always showed each song's own theme.
        var itemOverride = properties.TryGetValue("item.theme.override", out var value) && bool.TryParse(value, out var parsed) && parsed;
        settings.ItemThemesOverrideDefault = song is null || itemOverride;
    }

    private static async Task<Theme?> ReadGlobalThemeAsync(
        Dictionary<string, string> properties,
        string key,
        QueleaInstallation installation,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        if (!properties.TryGetValue(key, out var stored) || string.IsNullOrWhiteSpace(stored))
        {
            return null;
        }

        // The path is from the machine Quelea ran on; if it is gone (copied profile, other OS), look in the themes folder.
        var file = stored.Trim();
        if (!File.Exists(file))
        {
            var name = Path.GetFileName(file.Replace('\\', '/'));
            var local = Path.Combine(installation.ThemesDirectory, name);
            if (name.Length == 0 || !File.Exists(local))
            {
                warnings.Add($"Quelea's default theme file {stored} was not found.");
                return null;
            }

            file = local;
        }

        var info = new FileInfo(file);
        if (!string.Equals(info.Extension, ".th", StringComparison.OrdinalIgnoreCase) || info.Length > 64 * 1024)
        {
            warnings.Add($"Skipped Quelea default theme {info.Name}: not a theme file or too large.");
            return null;
        }

        var text = await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false);
        return QueleaThemeFormat.Parse(text);
    }

    private static Theme RemapMedia(Theme theme, Dictionary<string, string> mediaMap)
    {
        if (theme.BackgroundPath is not { } path)
        {
            return theme;
        }

        // Quelea stores either an absolute path or a name relative to its img/vid folder.
        if (mediaMap.TryGetValue(Path.GetFullPath(path), out var local) || mediaMap.TryGetValue(Path.GetFileName(path), out local))
        {
            return theme with { BackgroundPath = local };
        }

        return theme;
    }

    private static async Task<int> CopyDirectoryAsync(
        string source, string destination, Dictionary<string, string> map, List<string> warnings,
        CancellationToken cancellationToken, string pattern = "*")
    {
        if (!Directory.Exists(source))
        {
            return 0;
        }

        Directory.CreateDirectory(destination);
        var count = 0;
        foreach (var file in Directory.EnumerateFiles(source, pattern, SearchOption.TopDirectoryOnly).Order(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var info = new FileInfo(file);
            if (info.LinkTarget is not null)
            {
                warnings.Add($"Skipped symbolic link {info.Name}.");
                continue;
            }

            var target = Path.Combine(destination, info.Name);
            if (File.Exists(target) && new FileInfo(target).Length == info.Length)
            {
                map[info.FullName] = target;
                map[info.Name] = target;
                continue;
            }

            try
            {
                await using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
                await using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                map[info.FullName] = target;
                map[info.Name] = target;
                count++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warnings.Add($"Could not copy {info.Name}: {ex.Message}");
            }
        }

        return count;
    }
}
