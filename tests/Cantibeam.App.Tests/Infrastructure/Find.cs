using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;

namespace Cantibeam.App.Tests;

/// <summary>Finds dialogs and presses their buttons the way a user would, by the text on them.</summary>
internal static class Find
{
    /// <summary>Waits for the newest dialog of type <typeparamref name="T"/> that <paramref name="owner"/> opened.</summary>
    public static async Task<T> Dialog<T>(Window owner)
        where T : Window
    {
        await UI.WaitFor(() => owner.OwnedWindows.OfType<T>().Any(w => w.IsVisible), what: typeof(T).Name);
        UI.Pump();
        return owner.OwnedWindows.OfType<T>().Last(w => w.IsVisible);
    }

    private static bool Shows(object? content, string text) => content switch
    {
        string s => s == text,
        TextBlock t => t.Text == text,
        Panel p => p.Children.Any(c => Shows(c, text)),
        _ => false,
    };

    /// <summary>A button by its text, or for an icon button by the name screen readers use.</summary>
    public static Button Button(Visual root, string text) =>
        root.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => Shows(b.Content, text) || Avalonia.Automation.AutomationProperties.GetName(b) == text)
        ?? root.GetLogicalDescendants().OfType<Button>().FirstOrDefault(b => Shows(b.Content, text) || Avalonia.Automation.AutomationProperties.GetName(b) == text)
        ?? throw new InvalidOperationException($"No button \"{text}\".");

    public static void Click(Visual root, string text)
    {
        var button = Button(root, text);
        Assert.True(button.IsEffectivelyEnabled, $"The button \"{text}\" is disabled.");
        button.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        UI.Pump();
    }

    public static MenuItem MenuItem(Window window, string header) =>
        window.GetLogicalDescendants().OfType<MenuItem>().FirstOrDefault(m => m.Header as string == header)
        ?? throw new InvalidOperationException($"No menu item \"{header}\".");

    public static void ClickMenu(Window window, string header)
    {
        MenuItem(window, header).RaiseEvent(new RoutedEventArgs(Avalonia.Controls.MenuItem.ClickEvent));
        UI.Pump();
    }

    public static T Named<T>(Control root, string name)
        where T : Control =>
        root.FindControl<T>(name) ?? throw new InvalidOperationException($"No control named {name}.");
}
