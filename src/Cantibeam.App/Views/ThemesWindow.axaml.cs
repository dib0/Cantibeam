using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Cantibeam.App.Views;

public partial class ThemesWindow : Window
{
    public ThemesWindow() => InitializeComponent();

    private void OnClose(object? sender, RoutedEventArgs e) => Close(true);
}
