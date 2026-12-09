using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Cantibeam.App.ViewModels;

namespace Cantibeam.App.Views;

public partial class PlanPickerWindow : Window
{
    public PlanPickerWindow()
    {
        InitializeComponent();
        Opened += (_, _) => (string.IsNullOrWhiteSpace(AppIdBox.Text) ? AppIdBox : SecretBox).Focus();
    }

    private void OnOk(object? sender, RoutedEventArgs e) => Close((DataContext as PlanPickerViewModel)?.Choice);

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);

    private void OnPlanDoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((DataContext as PlanPickerViewModel)?.Choice is { } choice)
        {
            Close(choice);
        }
    }
}
