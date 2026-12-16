using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Cantibeam.App.Views;

public partial class OptionsWindow : Window
{
    public OptionsWindow()
    {
        InitializeComponent();
        Closed += (_, _) => Services.Midi.MidiController.Received -= OnMidi;
        Opened += (_, _) =>
        {
            Services.Midi.MidiController.Received += OnMidi;
            // Never taller than the screen the window opens on.
            if (Screens.ScreenFromWindow(this) is { } screen)
            {
                MaxHeight = screen.WorkingArea.Height / screen.Scaling - 40;
            }
        };
    }

    private void OnMidi(Core.Settings.MidiTrigger trigger) => (DataContext as ViewModels.OptionsViewModel)?.Heard(trigger);

    private void OnOk(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
