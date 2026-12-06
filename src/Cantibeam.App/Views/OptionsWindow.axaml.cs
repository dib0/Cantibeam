using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Cantibeam.App.Views;

public partial class OptionsWindow : Window
{
    public OptionsWindow()
    {
        InitializeComponent();
        Opened += (_, _) =>
        {
            // Never taller than the screen the window opens on.
            if (Screens.ScreenFromWindow(this) is { } screen)
            {
                MaxHeight = screen.WorkingArea.Height / screen.Scaling - 40;
            }
        };
    }

    private void OnOk(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
