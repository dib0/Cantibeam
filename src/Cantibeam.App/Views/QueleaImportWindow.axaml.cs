using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Cantibeam.App.ViewModels;

namespace Cantibeam.App.Views;

public partial class QueleaImportWindow : Window
{
    public QueleaImportWindow() => InitializeComponent();

    private async void OnBrowse(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Services.Loc.T("Quelea data folder") });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path && DataContext is QueleaImportViewModel vm)
        {
            vm.Folder = path;
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // Do not leave an import running behind a closed window.
        if (DataContext is QueleaImportViewModel { IsRunning: true })
        {
            e.Cancel = true;
        }

        base.OnClosing(e);
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close(true);
}
