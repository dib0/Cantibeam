using Avalonia.Controls;
using Avalonia.Interactivity;
using Cantibeam.App.ViewModels;

namespace Cantibeam.App.Views;

public partial class SongEditorWindow : Window
{
    public SongEditorWindow()
    {
        InitializeComponent();
        Opened += (_, _) => TitleBox.Focus();
        // A translation still running when the window closes would land in a song nobody sees.
        Closed += (_, _) =>
        {
            if (DataContext is SongEditorViewModel vm)
            {
                vm.AutoTranslateCancelCommand.Execute(null);
                vm.DetectSectionsCancelCommand.Execute(null);
            }
        };
    }

    private void OnSave(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SongEditorViewModel { CanSave: true })
        {
            Close(true);
        }
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);

    private void OnAddTranslation(object? sender, RoutedEventArgs e) =>
        (DataContext as SongEditorViewModel)?.Translations.Add(new TranslationEntry());
}
