using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Cantibeam.App.Views;

public partial class CountdownWindow : Window
{
    public CountdownWindow() => InitializeComponent();

    private void OnOk(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
