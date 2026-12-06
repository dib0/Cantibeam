using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Cantibeam.App.Views;

public partial class SongSheetWindow : Window
{
    public SongSheetWindow() => InitializeComponent();

    private void OnOk(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
