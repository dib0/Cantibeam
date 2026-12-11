using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Cantibeam.App.ViewModels;

namespace Cantibeam.App.Views;

/// <summary>Tools > Portal. All work is in <see cref="PortalViewModel"/>.</summary>
public partial class PortalWindow : Window
{
    public PortalWindow()
    {
        InitializeComponent();
        Opened += (_, _) =>
        {
            if (DataContext is PortalViewModel { IsLinked: false })
            {
                AddressBox.Focus();
            }
            else
            {
                ScheduleList.Focus();
            }
        };
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close(false);

    private void OnScheduleDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is PortalViewModel vm && vm.DownloadCommand.CanExecute(null))
        {
            vm.DownloadCommand.Execute(null);
        }
    }
}
