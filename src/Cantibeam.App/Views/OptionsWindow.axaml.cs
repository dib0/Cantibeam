using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Cantibeam.App.Views;

public partial class OptionsWindow : Window
{
    public OptionsWindow()
    {
        InitializeComponent();
        // Before the text box: it would take Backspace, Delete and the arrows itself.
        AddHandler(KeyDownEvent, OnShortcutKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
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

    /// <summary>A key pressed in a shortcut box becomes the action's shortcut.</summary>
    private void OnShortcutKeyDown(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (e.Source is TextBox { DataContext: ViewModels.ShortcutRow row } && row.Record(e.Key, e.KeyModifiers))
        {
            e.Handled = true;
        }
    }

    private void OnOk(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
