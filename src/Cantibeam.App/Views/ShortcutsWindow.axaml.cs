using Avalonia.Controls;
using Avalonia.Interactivity;
using Cantibeam.App.Services;
using Cantibeam.App.ViewModels;

namespace Cantibeam.App.Views;

/// <summary>One line of the keyboard shortcut table.</summary>
public sealed record ShortcutLine(string Keys, string Action);

/// <summary>Help > Keyboard shortcuts: every shortcut in a two-column table, as set in Options.</summary>
public partial class ShortcutsWindow : Window
{
    // The keys that cannot be changed. The actions are translated; the translation test reads them from the pairs below.
    public static readonly IReadOnlyList<(string Keys, string Action)> Shortcuts =
    [
        ("Ctrl+F", "Search songs"),
        ("Enter", "Add selected song / passage to schedule"),
        ("Shift+C, Shift+V 2...", "Jump to a section of the live song"),
        ("B, .", "Black screen"),
        ("Space, Esc", "In the Live panel: next slide, clear live"),
        ("Shift+F10", "Menu of the selected song or schedule item"),
        ("Alt+Up, Alt+Down", "Move schedule item"),
        ("F2", "Rename schedule item, or a presentation's slide in the preview"),
        ("Delete", "Remove schedule item"),
    ];

    public ShortcutsWindow()
        : this(null)
    {
    }

    /// <param name="map">The shortcuts in use; null shows the defaults.</param>
    public ShortcutsWindow(ShortcutMap? map)
    {
        InitializeComponent();
        map ??= new ShortcutMap(new Core.Settings.AppSettings());
        Rows.ItemsSource = Shortcuts.Select(s => new ShortcutLine(s.Keys, Loc.T(s.Action)))
            .Concat(ShortcutMap.Actions.Where(a => map.Gestures(a.Id).Count > 0).Select(a => new ShortcutLine(string.Join(", ", map.Gestures(a.Id)), a.Label)))
            .ToList();
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
