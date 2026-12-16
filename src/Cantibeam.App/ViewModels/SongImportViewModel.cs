using Cantibeam.App.Services;
using Cantibeam.Import.Songs;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cantibeam.App.ViewModels;

/// <summary>Imports songs from another program's files or database into the library.</summary>
public sealed partial class SongImportViewModel : ViewModelBase, IDisposable
{
    private readonly AppServices _services;
    private CancellationTokenSource? _cts;

    public SongImportViewModel(AppServices services)
    {
        _services = services;
        Format = Formats[0];
        AccountId = services.Settings.PlanningCenterApplicationId ?? string.Empty;
    }

    public IReadOnlyList<ISongFormat> Formats => SongFormats.All;

    // A drop-down whose list goes away (its row or window being taken down) sets null: the choice stays.
    public ISongFormat Format
    {
        get;
        set
        {
            if (value is not null && SetProperty(ref field, value))
            {
                OnPropertyChanged(nameof(BrowseText));
                OnFormatChanged(value);
            }
        }
    } = null!;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ImportCommand))]
    [NotifyPropertyChangedFor(nameof(SelectionText))]
    public partial IReadOnlyList<string> Paths { get; set; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ImportCommand))]
    public partial bool IsRunning { get; set; }

    /// <summary>For an online account: the application ID and the secret (never saved).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ImportCommand))]
    public partial string AccountId { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ImportCommand))]
    public partial string AccountSecret { get; set; } = string.Empty;

    public bool IsAccount => Format.Source == ImportSource.Account;

    [ObservableProperty] public partial double Progress { get; set; }
    [ObservableProperty] public partial bool IsIndeterminate { get; set; }
    [ObservableProperty] public partial string Log { get; set; } = string.Empty;

    /// <summary>Number of songs added or updated; the library refreshes when this is above zero.</summary>
    public int Imported { get; private set; }

    public string BrowseText => Format.Source switch
    {
        ImportSource.Folder => Loc.T("Choose folder..."),
        ImportSource.DatabaseFile => Loc.T("Choose database..."),
        _ => Loc.T("Choose files..."),
    };

    public string SelectionText => Paths.Count switch
    {
        0 => Loc.T("Nothing chosen yet."),
        1 => Paths[0],
        _ => Loc.F("{0} files chosen.", Paths.Count),
    };

    private void OnFormatChanged(ISongFormat value)
    {
        OnPropertyChanged(nameof(IsAccount));
        ImportCommand.NotifyCanExecuteChanged();
        Paths = [];
        Log = value.Hint;
    }

    private bool CanImport() => !IsRunning && (IsAccount
        ? !string.IsNullOrWhiteSpace(AccountId) && !string.IsNullOrWhiteSpace(AccountSecret)
        : Paths.Count > 0);

    [RelayCommand(CanExecute = nameof(CanImport))]
    private async Task ImportAsync()
    {
        IsRunning = true;
        IsIndeterminate = true;
        _cts = new CancellationTokenSource();
        var format = Format;
        var lines = new List<string>();
        try
        {
            var read = new Progress<int>(n => Log = Loc.F("Reading: {0}...", n));
            IReadOnlyList<string> input = Paths;
            if (format.Source == ImportSource.Account)
            {
                input = [AccountId.Trim(), AccountSecret.Trim()];
                _services.Settings.PlanningCenterApplicationId = AccountId.Trim();
                await _services.SaveSettingsAsync();
            }

            var result = await Task.Run(() => format.ReadAsync(input, read, _cts.Token));
            lines.AddRange(result.Warnings.Take(30).Select(w => Loc.F("Warning: {0}", w)));
            if (result.Warnings.Count > 30)
            {
                lines.Add(Loc.F("... and {0} more warnings.", result.Warnings.Count - 30));
            }

            if (result.Songs.Count == 0)
            {
                lines.Insert(0, Loc.T("No songs were found."));
                return;
            }

            IsIndeterminate = false;
            var total = result.Songs.Count;
            var saved = new Progress<int>(n =>
            {
                Progress = 100.0 * n / total;
                Log = Loc.F("Saving songs: {0}/{1}", n, total);
            });
            Imported = await _services.Songs.ImportAsync(result.Songs.Select(s => (s.Song, format.Key, s.SourceId)), saved, _cts.Token);
            lines.Insert(0, Imported == 1
                ? Loc.T("Imported 1 song. Importing the same file again updates it instead of adding a copy.")
                : Loc.F("Imported {0} songs. Importing the same files again updates them instead of adding copies.", Imported));
            Progress = 100;
        }
        catch (OperationCanceledException)
        {
            lines.Insert(0, Loc.T("Import cancelled. Nothing was saved."));
            Progress = 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            lines.Insert(0, Loc.F("Import failed: {0}", ex.Message));
            Progress = 0;
        }
        finally
        {
            IsRunning = false;
            IsIndeterminate = false;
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
