using System.Collections.ObjectModel;
using Cantibeam.App.Services;
using Cantibeam.Import.Quelea;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cantibeam.App.ViewModels;

public sealed partial class QueleaImportViewModel : ViewModelBase, IDisposable
{
    private readonly AppServices _services;
    private CancellationTokenSource? _cts;

    public QueleaImportViewModel(AppServices services)
    {
        _services = services;
        foreach (var install in QueleaInstallation.Discover())
        {
            Found.Add(install.Home);
        }

        Folder = Found.FirstOrDefault() ?? string.Empty;
        Log = Found.Count == 0
            ? Loc.T("No Quelea installation was found automatically. Choose its folder (usually .quelea in your home folder).")
            : Loc.F("Found {0} Quelea installation(s).", Found.Count);
    }

    public ObservableCollection<string> Found { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ImportCommand))]
    public partial string Folder { get; set; } = string.Empty;

    [ObservableProperty] public partial bool Songs { get; set; } = true;
    [ObservableProperty] public partial bool Themes { get; set; } = true;
    [ObservableProperty] public partial bool Bibles { get; set; } = true;
    [ObservableProperty] public partial bool Media { get; set; } = true;
    [ObservableProperty] public partial bool Settings { get; set; } = true;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ImportCommand))]
    public partial bool IsRunning { get; set; }

    [ObservableProperty] public partial double Progress { get; set; }
    [ObservableProperty] public partial bool IsIndeterminate { get; set; }
    [ObservableProperty] public partial string Log { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsDone { get; set; }

    private bool CanImport() => !IsRunning && !string.IsNullOrWhiteSpace(Folder);

    [RelayCommand(CanExecute = nameof(CanImport))]
    private async Task ImportAsync()
    {
        var install = QueleaInstallation.TryOpen(Folder);
        if (install is null)
        {
            Log = Loc.T("That folder does not look like a Quelea data folder (no database or quelea.properties).");
            return;
        }

        IsRunning = true;
        IsDone = false;
        _cts = new CancellationTokenSource();
        var lines = new List<string>();
        if (install.IsLikelyRunning)
        {
            lines.Add(Loc.T("Note: Quelea seems to be running. Close it first for the most complete import."));
        }

        var progress = new Progress<QueleaImportProgress>(p =>
        {
            IsIndeterminate = p.Total == 0;
            Progress = p.Total == 0 ? 0 : 100.0 * p.Done / p.Total;
            Log = string.Join(Environment.NewLine, lines.Append(p.Total > 0 ? $"{p.Stage}: {p.Done}/{p.Total}" : p.Stage + "..."));
        });

        try
        {
            var importer = new QueleaImporter(_services.Songs, _services.Paths);
            var options = new QueleaImportOptions { Songs = Songs, Themes = Themes, Bibles = Bibles, Media = Media, Settings = Settings };
            var result = await Task.Run(() => importer.ImportAsync(install, options, _services.Settings, progress, _cts.Token));
            if (result.SettingsImported)
            {
                await _services.SaveSettingsAsync();
            }

            await _services.ReloadThemesAsync();
            lines.Add(Loc.F("Imported {0}.", result));
            lines.AddRange(result.Warnings.Take(30).Select(w => Loc.F("Warning: {0}", w)));
            if (result.Warnings.Count > 30)
            {
                lines.Add(Loc.F("... and {0} more warnings.", result.Warnings.Count - 30));
            }

            IsDone = true;
        }
        catch (OperationCanceledException)
        {
            lines.Add(Loc.T("Import cancelled. Songs imported before cancelling were rolled back."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException)
        {
            lines.Add(Loc.F("Import failed: {0}", ex.Message));
        }
        finally
        {
            IsRunning = false;
            IsIndeterminate = false;
            Progress = IsDone ? 100 : 0;
            Log = string.Join(Environment.NewLine, lines);
            _cts.Dispose();
            _cts = null;
        }
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
    }
}
