using Cantibeam.App.Services;
using Cantibeam.Core.Themes;

namespace Cantibeam.App.Tests.Services;

public sealed class AppServicesTests
{
    [Fact]
    public Task A_new_data_folder_gets_default_themes_and_folders() => UI.Run(async () =>
    {
        using var data = await TestData.CreateAsync();
        var services = data.Services;
        Assert.True(Directory.Exists(data.Paths.RecoveryDirectory));
        Assert.True(Directory.Exists(data.Paths.ImagesDirectory));
        Assert.Equal(["Black on White", "Lower Third", "White on Black", "Yellow on Blue"], services.Themes.Select(t => t.Name).Order());

        // Item themes win over the default; Bible passages can have their own.
        Assert.Equal("Lower Third", services.ResolveTheme(false, "Lower Third").Name);
        Assert.Equal(services.Settings.DefaultThemeName, services.ResolveTheme(false, null, "missing").Name);
        services.Settings.DefaultBibleThemeName = "Black on White";
        Assert.Equal("Black on White", services.ResolveTheme(true).Name);

        // Renderer made on first use, in the cache folder.
        Assert.Same(services.Presentations, services.Presentations);
    });

    [Fact]
    public Task Themes_and_settings_are_kept_across_starts() => UI.Run(async () =>
    {
        using var data = await TestData.CreateAsync();
        await data.Services.Songs.SaveThemeAsync(Theme.Default with { Name = "Mine" }, TestContext.Current.CancellationToken);
        data.Services.Settings.ChurchCcliNumber = "12345";
        await data.Services.SaveSettingsAsync();
        await data.Services.ReloadThemesAsync(TestContext.Current.CancellationToken);
        Assert.Contains(data.Services.Themes, t => t.Name == "Mine");

        using var again = await AppServices.StartAsync(data.Paths, TestContext.Current.CancellationToken);
        Assert.Equal("12345", again.Settings.ChurchCcliNumber);
        Assert.Equal(5, again.Themes.Count);
    });

    [Fact]
    public Task Bibles_load_with_their_errors() => UI.Run(async () =>
    {
        using var data = await TestData.CreateAsync();
        TestFiles.Bible(Path.Combine(data.Paths.BiblesDirectory, "good.xml"));
        await File.WriteAllTextAsync(Path.Combine(data.Paths.BiblesDirectory, "empty.xml"), "<XMLBIBLE />", TestContext.Current.CancellationToken);
        var errors = await data.Services.LoadBiblesAsync(TestContext.Current.CancellationToken);
        Assert.Single(errors);
        Assert.Equal("Test Bible", Assert.Single(data.Services.Bibles.Bibles).Name);
    });

    [Fact]
    public Task A_damaged_song_database_does_not_stop_the_start() => UI.Run(async () =>
    {
        using var data = await TestData.CreateAsync();
        var paths = data.Paths;
        data.Services.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        await File.WriteAllTextAsync(paths.DatabaseFile, new string('x', 4096), TestContext.Current.CancellationToken);

        using var again = await AppServices.StartAsync(paths, TestContext.Current.CancellationToken);

        var repaired = Assert.IsType<Cantibeam.Core.Storage.DatabaseRepairResult>(again.DatabaseRepaired);
        Assert.True(File.Exists(repaired.DamagedCopy));
        Assert.Equal(0, await again.Songs.CountAsync(TestContext.Current.CancellationToken));
    });

    [Fact]
    public async Task A_data_folder_is_required() =>
        await Assert.ThrowsAsync<ArgumentNullException>(() => AppServices.StartAsync(null!, TestContext.Current.CancellationToken));
}
