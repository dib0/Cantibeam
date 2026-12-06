using System.Collections.ObjectModel;
using Cantibeam.Core.Bible;
using Cantibeam.Core.Settings;
using Cantibeam.Core.Storage;
using Cantibeam.Core.Themes;

namespace Cantibeam.App.Services;

/// <summary>Application-wide services, created once at startup.</summary>
public sealed class AppServices : IDisposable
{
    private AppServices(AppPaths paths, SettingsStore store, AppSettings settings, SongRepository songs)
    {
        Paths = paths;
        SettingsStore = store;
        Settings = settings;
        Songs = songs;
    }

    public AppPaths Paths { get; }
    public SettingsStore SettingsStore { get; }
    public AppSettings Settings { get; }
    public SongRepository Songs { get; }
    public BibleLibrary Bibles { get; } = new();
    public ObservableCollection<Theme> Themes { get; } = [];

    /// <summary>Renders PDF and PowerPoint pages to pictures.</summary>
    public PresentationRenderer Presentations => _presentations ??= new PresentationRenderer(Paths.CacheDirectory);

    private PresentationRenderer? _presentations;

    public static async Task<AppServices> StartAsync(CancellationToken cancellationToken = default)
    {
        var paths = AppPaths.Resolve();
        paths.EnsureCreated();
        var store = new SettingsStore(paths.SettingsFile);
        var settingsTask = store.LoadAsync(cancellationToken);
        var songs = new SongRepository(paths.DatabaseFile);
        await songs.InitialiseAsync(cancellationToken).ConfigureAwait(false);
        var services = new AppServices(paths, store, await settingsTask.ConfigureAwait(false), songs);
        await services.ReloadThemesAsync(cancellationToken).ConfigureAwait(false);
        return services;
    }

    /// <summary>Loads Bibles in the background; returns load errors.</summary>
    public Task<IReadOnlyList<string>> LoadBiblesAsync(CancellationToken cancellationToken = default) =>
        Bibles.LoadDirectoryAsync(Paths.BiblesDirectory, cancellationToken);

    public async Task ReloadThemesAsync(CancellationToken cancellationToken = default)
    {
        var themes = await Songs.GetThemesAsync(cancellationToken).ConfigureAwait(false);
        if (themes.Count == 0)
        {
            foreach (var theme in DefaultThemes())
            {
                await Songs.SaveThemeAsync(theme, cancellationToken).ConfigureAwait(false);
            }

            themes = await Songs.GetThemesAsync(cancellationToken).ConfigureAwait(false);
        }

        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            Themes.Clear();
            foreach (var theme in themes)
            {
                Themes.Add(theme);
            }
        });
    }

    public Theme ResolveTheme(bool isBiblePassage, params string?[] itemThemeNames) =>
        ThemeResolver.Resolve([.. Themes], Settings, isBiblePassage, itemThemeNames);

    public Task SaveSettingsAsync() => SettingsStore.SaveAsync(Settings);

    private static IEnumerable<Theme> DefaultThemes() =>
    [
        Theme.Default,
        new Theme { Name = "Black on White", FontColor = ThemeColor.Black, BackgroundColor = ThemeColor.White, Shadow = new TextShadow { Enabled = false } },
        new Theme { Name = "Yellow on Blue", FontColor = new ThemeColor(255, 220, 80), BackgroundColor = new ThemeColor(16, 32, 96), Bold = true },
        new Theme { Name = "Lower Third", BackgroundColor = new ThemeColor(0, 177, 64), Position = TextPosition.BottomCenter, Bold = true },
    ];

    public void Dispose()
    {
        Songs.Dispose();
        _presentations?.Dispose();
        SettingsStore.Dispose();
    }
}
