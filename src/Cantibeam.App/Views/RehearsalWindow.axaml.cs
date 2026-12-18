using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Cantibeam.App.ViewModels;

namespace Cantibeam.App.Views;

public partial class RehearsalWindow : Window
{
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };

    public RehearsalWindow()
    {
        InitializeComponent();
        _clock.Tick += (_, _) => (DataContext as RehearsalViewModel)?.Tick();
        Opened += (_, _) => _clock.Start();
        Closed += (_, _) => _clock.Stop();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is RehearsalViewModel vm)
            {
                vm.CloseRequested += (_, _) => Close();
            }
        };
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
    }

    // The arrow keys, Space and Page Up/Down go through the slides, as a presenter's clicker does.
    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (DataContext is not RehearsalViewModel { IsRehearsing: true } vm || e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        var command = e.Key switch
        {
            Key.Right or Key.Down or Key.Space or Key.PageDown => vm.NextCommand,
            Key.Left or Key.Up or Key.PageUp => vm.PreviousCommand,
            _ => null,
        };
        if (command is not null)
        {
            if (command.CanExecute(null))
            {
                command.Execute(null);
            }

            e.Handled = true;
        }
    }

    private void OnItemChosen(object? sender, SelectionChangedEventArgs e)
    {
        if (DataContext is RehearsalViewModel vm && sender is ListBox { SelectedItem: RehearsalItem item } && !ReferenceEquals(item, vm.Current))
        {
            vm.GoToCommand.Execute(item);
        }
    }

    private async void OnCopyReport(object? sender, RoutedEventArgs e)
    {
        if (DataContext is RehearsalViewModel vm && Clipboard is { } clipboard && vm.ReportText.Length > 0)
        {
            await clipboard.SetTextAsync(vm.ReportText);
            CopyStatus.Text = Services.Loc.T("Copied.");
        }
    }

    private void OnFindingDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is RehearsalViewModel vm && vm.GoToItemCommand.CanExecute(null))
        {
            vm.GoToItemCommand.Execute(null);
        }
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
