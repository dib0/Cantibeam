using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Cantibeam.App.ViewModels;

namespace Cantibeam.App.Views;

public partial class SongEditorWindow : Window
{
    public SongEditorWindow()
    {
        InitializeComponent();
        Opened += (_, _) => TitleBox.Focus();

        // Enter in the language box translates; without this it would press Save and close the editor.
        AutoTranslateLanguageBox.AddHandler(KeyDownEvent, OnLanguageKeyDown, RoutingStrategies.Tunnel);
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

    private void OnLanguageKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || AutoTranslateLanguageBox.IsDropDownOpen)
        {
            return;
        }

        e.Handled = true;
        if (DataContext is SongEditorViewModel vm && vm.AutoTranslateCommand.CanExecute(null))
        {
            vm.AutoTranslateCommand.Execute(null);
        }
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);

    private void OnAddTranslation(object? sender, RoutedEventArgs e) =>
        (DataContext as SongEditorViewModel)?.Translations.Add(new TranslationEntry());
}
