using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Cantibeam.App.ViewModels;

namespace Cantibeam.App.Views;

public partial class RestoreBackupWindow : Window
{
    public RestoreBackupWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is RestoreBackupViewModel vm)
            {
                vm.CloseRequested += (_, _) => Close();
            }
        };
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is RestoreBackupViewModel vm && vm.RestoreCommand.CanExecute(null))
        {
            vm.RestoreCommand.Execute(null);
        }
    }
}
