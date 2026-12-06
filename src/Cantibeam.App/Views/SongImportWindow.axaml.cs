using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Cantibeam.App.ViewModels;
using Cantibeam.Import.Songs;

namespace Cantibeam.App.Views;

public partial class SongImportWindow : Window
{
    public SongImportWindow() => InitializeComponent();

    private async void OnBrowse(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SongImportViewModel vm)
        {
            return;
        }

        var format = vm.Format;
        if (format.Source == ImportSource.Folder)
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = format.Name });
            vm.Paths = [.. folders.Select(f => f.TryGetLocalPath()).OfType<string>()];
            return;
        }

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = format.Name,
            AllowMultiple = format.Source == ImportSource.Files,
            FileTypeFilter = [new FilePickerFileType(format.Name) { Patterns = [.. format.Patterns] }, FilePickerFileTypes.All],
        });
        vm.Paths = [.. files.Select(f => f.TryGetLocalPath()).OfType<string>()];
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // Do not leave an import running behind a closed window.
        if (DataContext is SongImportViewModel { IsRunning: true })
        {
            e.Cancel = true;
        }

        base.OnClosing(e);
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close(true);
}
