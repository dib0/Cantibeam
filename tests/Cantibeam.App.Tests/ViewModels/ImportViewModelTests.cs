using Cantibeam.App.ViewModels;
using Cantibeam.Core.Songs;
using Cantibeam.Import.Songs;

namespace Cantibeam.App.Tests.ViewModels;

public sealed class ImportViewModelTests
{
    /// <summary>A song format that answers from a script, so no files or online accounts are needed.</summary>
    private sealed class ScriptedFormat(ImportSource source, Func<IReadOnlyList<string>, CancellationToken, Task<SongReadResult>> read) : ISongFormat
    {
        public List<IReadOnlyList<string>> Inputs { get; } = [];

        public string Key => "scripted";

        public string Name => "Scripted";

        public string Hint => "Pick anything.";

        public ImportSource Source => source;

        public IReadOnlyList<string> Patterns => ["*.txt"];

        public Task<SongReadResult> ReadAsync(IReadOnlyList<string> paths, IProgress<int>? progress = null, CancellationToken cancellationToken = default)
        {
            Inputs.Add(paths);
            progress?.Report(1);
            return read(paths, cancellationToken);
        }
    }

    private static SongReadResult Songs(int count, int warnings = 0) => new(
        [.. Enumerable.Range(1, count).Select(i => new ImportedSong(new Song { Title = $"Song {i}", Lyrics = "Verse 1\nWords" }, $"id{i}"))],
        [.. Enumerable.Range(1, warnings).Select(i => $"warning {i}")]);

    [Fact]
    public Task Song_files_are_imported_and_counted() => UI.Run(async () =>
    {
        using var data = await TestData.CreateAsync();
        using var vm = new SongImportViewModel(data.Services);
        Assert.Same(SongFormats.All[0], vm.Format);
        Assert.False(vm.IsAccount);
        Assert.Equal("Nothing chosen yet.", vm.SelectionText);
        Assert.Equal("Choose files...", vm.BrowseText);
        Assert.False(vm.ImportCommand.CanExecute(null));

        var chordPro = SongFormats.All.First(f => f.Key.Contains("chordpro", StringComparison.OrdinalIgnoreCase));
        vm.Format = chordPro;
        Assert.Equal(chordPro.Hint, vm.Log);
        var file = data.File("song.cho");
        await File.WriteAllTextAsync(file, "{title: Imported}\n{start_of_verse}\n[G]Words of the song\n{end_of_verse}\n", TestContext.Current.CancellationToken);
        vm.Paths = [file];
        Assert.Equal(file, vm.SelectionText);
        Assert.True(vm.ImportCommand.CanExecute(null));

        await vm.ImportCommand.ExecuteAsync(null);

        Assert.Equal(1, vm.Imported);
        Assert.Equal(100, vm.Progress);
        Assert.False(vm.IsRunning);
        Assert.StartsWith("Imported 1 song.", vm.Log, StringComparison.Ordinal);
        Assert.Equal("Imported", (await data.Services.Songs.GetAllSummariesAsync(TestContext.Current.CancellationToken)).Single().Title);

        vm.Paths = [file, file];
        Assert.Equal("2 files chosen.", vm.SelectionText);
        vm.Format = SongFormats.All.First(f => f.Source == ImportSource.Folder);
        Assert.Empty(vm.Paths);
        Assert.Equal("Choose folder...", vm.BrowseText);
        vm.Format = SongFormats.All.First(f => f.Source == ImportSource.DatabaseFile);
        Assert.Equal("Choose database...", vm.BrowseText);
    });

    [Fact]
    public Task Many_songs_and_warnings_are_summarised() => UI.Run(async () =>
    {
        using var data = await TestData.CreateAsync();
        using var vm = new SongImportViewModel(data.Services) { Format = new ScriptedFormat(ImportSource.Files, (_, _) => Task.FromResult(Songs(3, warnings: 32))) };
        vm.Paths = ["x"];
        await vm.ImportCommand.ExecuteAsync(null);
        var lines = vm.Log.Split(Environment.NewLine);
        Assert.StartsWith("Imported 3 songs.", lines[0], StringComparison.Ordinal);
        Assert.Equal("Warning: warning 1", lines[1]);
        Assert.Equal("... and 2 more warnings.", lines[^1]);
        Assert.Equal(31 + 1, lines.Length);
    });

    [Fact]
    public Task Nothing_found_failures_and_cancelling_are_reported() => UI.Run(async () =>
    {
        using var data = await TestData.CreateAsync();
        using var vm = new SongImportViewModel(data.Services) { Format = new ScriptedFormat(ImportSource.Files, (_, _) => Task.FromResult(Songs(0, warnings: 1))) };
        vm.Paths = ["x"];
        await vm.ImportCommand.ExecuteAsync(null);
        Assert.Equal("No songs were found." + Environment.NewLine + "Warning: warning 1", vm.Log);
        Assert.Equal(0, vm.Imported);

        vm.Format = new ScriptedFormat(ImportSource.Files, (_, _) => throw new InvalidDataException("bad file"));
        vm.Paths = ["x"];
        await vm.ImportCommand.ExecuteAsync(null);
        Assert.Equal("Import failed: bad file", vm.Log);
        Assert.Equal(0, vm.Progress);

        var started = new TaskCompletionSource();
        vm.Format = new ScriptedFormat(ImportSource.Files, async (_, token) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            return Songs(1);
        });
        vm.Paths = ["x"];
        var running = vm.ImportCommand.ExecuteAsync(null);
        await started.Task;
        Assert.True(vm.IsRunning);
        Assert.False(vm.ImportCommand.CanExecute(null));
        vm.CancelCommand.Execute(null);
        await running;
        Assert.Equal("Import cancelled. Nothing was saved.", vm.Log);
        vm.CancelCommand.Execute(null);
    });

    [Fact]
    public Task An_online_account_needs_both_fields_and_remembers_the_id() => UI.Run(async () =>
    {
        using var data = await TestData.CreateAsync();
        data.Services.Settings.PlanningCenterApplicationId = "saved-id";
        var format = new ScriptedFormat(ImportSource.Account, (_, _) => Task.FromResult(Songs(1)));
        using var vm = new SongImportViewModel(data.Services);
        Assert.Equal("saved-id", vm.AccountId);
        vm.Format = format;
        Assert.True(vm.IsAccount);
        Assert.False(vm.ImportCommand.CanExecute(null));
        vm.AccountId = " app-id ";
        vm.AccountSecret = " secret ";
        Assert.True(vm.ImportCommand.CanExecute(null));

        await vm.ImportCommand.ExecuteAsync(null);

        Assert.Equal(["app-id", "secret"], format.Inputs.Single());
        Assert.Equal("app-id", data.Services.Settings.PlanningCenterApplicationId);
        Assert.Equal("app-id", (await data.Services.SettingsStore.LoadAsync(TestContext.Current.CancellationToken)).PlanningCenterApplicationId);
        Assert.Equal(1, vm.Imported);
    });

    [Fact]
    public Task Disposing_stops_a_running_song_import() => UI.Run(async () =>
    {
        using var data = await TestData.CreateAsync();
        var started = new TaskCompletionSource();
        var vm = new SongImportViewModel(data.Services)
        {
            Format = new ScriptedFormat(ImportSource.Files, async (_, token) =>
            {
                started.SetResult();
                await Task.Delay(Timeout.Infinite, token);
                return Songs(1);
            }),
        };
        vm.Paths = ["x"];
        var running = vm.ImportCommand.ExecuteAsync(null);
        await started.Task;
        vm.Dispose();
        await running;
        Assert.StartsWith("Import cancelled.", vm.Log, StringComparison.Ordinal);
    });

    private static string QueleaHome(TestData data, bool withDatabase)
    {
        var home = Path.Combine(data.Root, "quelea-home");
        Directory.CreateDirectory(home);
        File.WriteAllText(Path.Combine(home, "quelea.properties"), "church.ccli.num=4242\n");
        if (withDatabase)
        {
            var target = Directory.CreateDirectory(Path.Combine(home, "database_new")).FullName;
            foreach (var file in Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures", "quelea", "database_new")))
            {
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
            }
        }

        return home;
    }

    [Fact]
    public Task A_Quelea_folder_is_imported() => UI.Run(async () =>
    {
        using var data = await TestData.CreateAsync();
        using var vm = new QueleaImportViewModel(data.Services);
        Assert.False(vm.IsRunning);
        Assert.NotEmpty(vm.Log);

        vm.Folder = data.Root;
        await vm.ImportCommand.ExecuteAsync(null);
        Assert.StartsWith("That folder does not look like a Quelea data folder", vm.Log, StringComparison.Ordinal);

        vm.Folder = QueleaHome(data, withDatabase: true);
        vm.Media = false;
        vm.Bibles = false;
        Assert.True(vm.Songs && vm.Themes && vm.Settings);
        await vm.ImportCommand.ExecuteAsync(null);

        Assert.True(vm.IsDone);
        Assert.Equal(100, vm.Progress);
        Assert.False(vm.IsIndeterminate);
        Assert.StartsWith("Imported ", vm.Log, StringComparison.Ordinal);
        Assert.True(await data.Services.Songs.CountAsync(TestContext.Current.CancellationToken) > 0);
        Assert.Equal("4242", data.Services.Settings.ChurchCcliNumber);
        Assert.Equal("4242", (await data.Services.SettingsStore.LoadAsync(TestContext.Current.CancellationToken)).ChurchCcliNumber);
    });

    [Fact]
    public Task A_Quelea_import_without_settings_leaves_them_alone_and_notes_a_running_Quelea() => UI.Run(async () =>
    {
        using var data = await TestData.CreateAsync();
        using var vm = new QueleaImportViewModel(data.Services);
        var home = QueleaHome(data, withDatabase: true);
        await File.WriteAllTextAsync(Path.Combine(home, "database_new", "database_new.lck"), "lock", TestContext.Current.CancellationToken);
        vm.Folder = home;
        vm.Settings = false;
        vm.Songs = false;
        await vm.ImportCommand.ExecuteAsync(null);
        Assert.StartsWith("Note: Quelea seems to be running.", vm.Log, StringComparison.Ordinal);
        Assert.NotEqual("4242", data.Services.Settings.ChurchCcliNumber);
    });

    [Fact]
    public Task A_Quelea_import_can_be_cancelled() => UI.Run(async () =>
    {
        using var data = await TestData.CreateAsync();
        var vm = new QueleaImportViewModel(data.Services) { Folder = QueleaHome(data, withDatabase: true) };
        var running = vm.ImportCommand.ExecuteAsync(null);
        vm.CancelCommand.Execute(null);
        await running;
        Assert.False(vm.IsRunning);
        Assert.Equal("Import cancelled. Songs imported before cancelling were rolled back.", vm.Log);
        Assert.False(vm.IsDone);
        Assert.Equal(0, vm.Progress);
        vm.Dispose();
        vm.CancelCommand.Execute(null);
    });
}
