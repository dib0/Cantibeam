using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Cantibeam.App.ViewModels;

namespace Cantibeam.App.Views;

public partial class TemplatesWindow : Window
{
    public TemplatesWindow()
    {
        InitializeComponent();
        Opened += (_, _) => TemplateList.Focus();
    }

    private void OnUse(object? sender, RoutedEventArgs e) => Close((DataContext as TemplatesViewModel)?.CanUse == true);

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);

    private void OnTemplateDoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((DataContext as TemplatesViewModel)?.CanUse == true)
        {
            Close(true);
        }
    }
}
