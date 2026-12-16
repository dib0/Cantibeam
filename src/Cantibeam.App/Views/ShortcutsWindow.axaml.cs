using Avalonia.Controls;
using Avalonia.Interactivity;
using Cantibeam.App.Services;

namespace Cantibeam.App.Views;

/// <summary>One line of the keyboard shortcut table.</summary>
public sealed record ShortcutRow(string Keys, string Action);

/// <summary>Help > Keyboard shortcuts: every shortcut in a two-column table.</summary>
public partial class ShortcutsWindow : Window
{
    // The actions are translated; the translation test reads them from the pairs below.
    public static readonly IReadOnlyList<(string Keys, string Action)> Shortcuts =
    [
        ("Ctrl+F", "Search songs"),
        ("Enter", "Add selected song / passage to schedule"),
        ("F5, Ctrl+Enter", "Go live with the previewed item"),
        ("F7", "Check before the service"),
        ("Page Down, Ctrl+Right", "Next slide"),
        ("Page Up, Ctrl+Left", "Previous slide"),
        ("Shift+C, Shift+V 2...", "Jump to a section of the live song"),
        ("B, ., Ctrl+B", "Black screen"),
        ("Ctrl+T", "Hide text (background only)"),
        ("Ctrl+L", "Show the logo"),
        ("Ctrl+Shift+T", "Hide the background (text on black)"),
        ("Ctrl+Shift+N", "Hide the notices"),
        ("Ctrl+Shift+C", "Live captions on or off"),
        ("Space, Esc", "In the Live panel: next slide, clear live"),
        ("Ctrl+Z", "Undo the last schedule change or clear live"),
        ("Ctrl+Y, Ctrl+Shift+Z", "Redo"),
        ("Shift+F10", "Menu of the selected song or schedule item"),
        ("Ctrl+Shift+P", "Show/hide projector"),
        ("Ctrl+P", "Print song sheet"),
        ("Alt+Up, Alt+Down", "Move schedule item"),
        ("Delete", "Remove schedule item"),
        ("Ctrl+N", "New song"),
        ("Ctrl+O, Ctrl+S", "Open / save schedule"),
    ];

    public ShortcutsWindow()
    {
        InitializeComponent();
        Rows.ItemsSource = Shortcuts.Select(s => new ShortcutRow(s.Keys, Loc.T(s.Action))).ToList();
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
