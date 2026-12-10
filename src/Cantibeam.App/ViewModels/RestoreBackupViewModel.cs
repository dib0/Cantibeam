using Cantibeam.App.Services;
using Cantibeam.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cantibeam.App.ViewModels;

/// <summary>File > Restore backup: the backups found in the backup folders, newest first, or another backup file.</summary>
public sealed partial class RestoreBackupViewModel(IReadOnlyList<BackupFile> backups, string folder, IDialogService dialogs) : ViewModelBase
{
    public IReadOnlyList<BackupFile> Backups { get; } = backups;

    public bool HasBackups => Backups.Count > 0;

    /// <summary>Where automatic backups are kept.</summary>
    public string FolderText { get; } = Loc.F("Automatic backups are kept in {0}", folder);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand))]
    public partial BackupFile? Selected { get; set; } = backups.Count > 0 ? backups[0] : null;

    /// <summary>The backup file to restore, once one was chosen.</summary>
    public string? Chosen { get; private set; }

    /// <summary>Raised when the window should close.</summary>
    public event EventHandler? CloseRequested;

    private bool CanRestore() => Selected is not null;

    [RelayCommand(CanExecute = nameof(CanRestore))]
    private void Restore()
    {
        Chosen = Selected?.Path;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private async Task ChooseFileAsync()
    {
        if (await dialogs.OpenFileAsync(Loc.T("Choose a backup"), new FileFilter(Loc.T("Zip file"), "*.zip")) is { } file)
        {
            Chosen = file;
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }
    }
}
