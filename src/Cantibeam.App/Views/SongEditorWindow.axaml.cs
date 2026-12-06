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
