using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Cantibeam.App.Views;

/// <summary>Asks for a name: closes with what was typed, or with null when cancelled.</summary>
public sealed class NameWindow : Window
{
    /// <param name="title">The window's title.</param>
    /// <param name="label">What the name is of, above the box.</param>
    /// <param name="name">The name to start from.</param>
    /// <param name="hint">A line of explanation below the box, if any.</param>
    public NameWindow(string title, string label, string name, string? hint = null)
    {
        Title = title;
        Width = 480;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var box = new TextBox { Text = name, MaxLength = 200 };
        AutomationProperties.SetName(box, label);

        var ok = new Button { Content = Services.Loc.T("OK"), IsDefault = true };
        ok.Classes.Add("accent");
        ok.Click += (_, _) => Close(box.Text ?? string.Empty);
        var cancel = new Button { Content = Services.Loc.T("Cancel"), IsCancel = true };
        cancel.Click += (_, _) => Close(null);

        var panel = new StackPanel { Margin = new Thickness(20), Spacing = 8, Children = { new TextBlock { Text = label }, box } };
        if (!string.IsNullOrEmpty(hint))
        {
            var line = new TextBlock { Text = hint, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
            line.Classes.Add("subtle");
            panel.Children.Add(line);
        }

        panel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0),
            Children = { ok, cancel },
        });
        Content = panel;

        // Typing replaces the old name at once.
        Opened += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
        };
    }
}
