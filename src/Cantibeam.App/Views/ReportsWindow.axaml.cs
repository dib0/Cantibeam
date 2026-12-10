using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Cantibeam.App.Views;

public partial class ReportsWindow : Window
{
    public ReportsWindow() => InitializeComponent();

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
