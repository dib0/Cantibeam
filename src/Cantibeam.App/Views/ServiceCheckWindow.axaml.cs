using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Cantibeam.App.ViewModels;

namespace Cantibeam.App.Views;

public partial class ServiceCheckWindow : Window
{
    public ServiceCheckWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is ServiceCheckViewModel vm)
            {
                vm.CloseRequested += (_, _) => Close();
            }
        };
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is ServiceCheckViewModel vm && vm.GoToItemCommand.CanExecute(null))
        {
            vm.GoToItemCommand.Execute(null);
        }
    }
}
