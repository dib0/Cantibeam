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

    /// <summary>Copies of unsaved work, for restoring after a crash.</summary>
    public Core.Recovery.RecoveryStore Recovery { get; private init; } = null!;

    /// <summary>What the restore planned for this start did; null when there was none.</summary>
    public RestoreResult? Restored { get; private init; }

    /// <summary>What was done because the song database could not be opened; null when it opened.</summary>
    public DatabaseRepairResult? DatabaseRepaired { get; private init; }

    /// <summary>Renders PDF and PowerPoint pages to pictures.</summary>
    public PresentationRenderer Presentations => _presentations ??= new PresentationRenderer(Paths.CacheDirectory);

    private PresentationRenderer? _presentations;

    public static Task<AppServices> StartAsync(CancellationToken cancellationToken = default) =>
        StartAsync(AppPaths.Resolve(), cancellationToken);

    /// <summary>Starts with the data in <paramref name="paths"/> (tests use a temporary folder).</summary>
    public static async Task<AppServices> StartAsync(AppPaths paths, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        paths.EnsureCreated();

        // Before anything is opened: a restore swaps the song database and settings.
        var restored = await LibraryRestore.ApplyPendingAsync(paths, DateTime.Now, cancellationToken).ConfigureAwait(false);
        if (restored is not null)
        {
            // A backup holds no empty folders: make those the program expects again.
            paths.EnsureCreated();
        }

        var store = new SettingsStore(paths.SettingsFile);
        var settingsTask = store.LoadAsync(cancellationToken);
        var songs = new SongRepository(paths.DatabaseFile);
        DatabaseRepairResult? repaired = null;
        try
        {
            await songs.InitialiseAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Microsoft.Data.Sqlite.SqliteException ex)
        {
            // A damaged song database must not keep Cantibeam from starting (and from its backups): put the newest
            // backup's songs back, or start empty. The damaged file is kept.
            songs.Dispose();
            var settings = await settingsTask.ConfigureAwait(false);
            repaired = await DatabaseRepair.RepairAsync(paths, [AutomaticBackup.FolderFor(paths, settings), paths.BackupsDirectory], ex.Message, DateTime.Now, cancellationToken).ConfigureAwait(false);
            songs = new SongRepository(paths.DatabaseFile);
            await songs.InitialiseAsync(cancellationToken).ConfigureAwait(false);
        }

        var services = new AppServices(paths, store, await settingsTask.ConfigureAwait(false), songs)
        {
            Recovery = new Core.Recovery.RecoveryStore(paths.RecoveryDirectory),
            Restored = restored,
            DatabaseRepaired = repaired,
        };
        await services.ReloadThemesAsync(cancellationToken).ConfigureAwait(false);
        return services;
    }

    private Core.Bible.ApiBibleClient? _apiBible;
    private string? _onlineKey;

    /// <summary>Reaches API.Bible; tests put their own here. Null is the real service.</summary>
    internal Func<System.Net.Http.HttpMessageHandler>? ApiBibleHandler { get; set; }

    /// <summary>Offers the online Bibles chosen in Options; those already in use keep the text they have.</summary>
    public void ApplyOnlineBibles()
    {
        var key = Settings.ApiBibleKeyValue;
        var wanted = string.IsNullOrEmpty(key) ? [] : Settings.OnlineBibles;
        var now = key + "|" + string.Join('|', wanted.Select(b => b.Id));
        if (now == _onlineKey || wanted.Count == 0 && Bibles.Online.Count == 0)
        {
            return;
        }

        _onlineKey = now;
        _apiBible?.Dispose();
        _apiBible = wanted.Count == 0 ? null : new Core.Bible.ApiBibleClient(key!, ApiBibleHandler?.Invoke());
        Bibles.SetOnline(wanted.Select(b => Core.Bible.OnlineBibleText.Create(b, _apiBible!)));
    }

    /// <summary>Loads Bibles in the background; returns load errors.</summary>
    public Task<IReadOnlyList<string>> LoadBiblesAsync(CancellationToken cancellationToken = default)
    {
        ApplyOnlineBibles();
        return Bibles.LoadDirectoryAsync(Paths.BiblesDirectory, cancellationToken);
    }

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
        Recovery.Dispose();
        _presentations?.Dispose();
        _apiBible?.Dispose();
        SettingsStore.Dispose();
    }
}
