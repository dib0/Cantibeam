using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Cantibeam.App.Views;

public partial class WebItemWindow : Window
{
    public WebItemWindow() => InitializeComponent();

    private void OnOk(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
