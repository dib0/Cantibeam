using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Cantibeam.App.ViewModels;

namespace Cantibeam.App.Views;

public partial class NoticesWindow : Window
{
    public NoticesWindow()
    {
        InitializeComponent();
        Opened += (_, _) => NoticeText.Focus();
    }

    private void OnTextKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is NoticesViewModel vm && vm.AddCommand.CanExecute(null))
        {
            vm.AddCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close(true);
}
