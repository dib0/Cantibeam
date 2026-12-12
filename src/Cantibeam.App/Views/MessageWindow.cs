using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Cantibeam.App.Views;

/// <summary>A small message or confirmation dialog.</summary>
public sealed class MessageWindow : Window
{
    private MessageWindow(string title, string message, string? confirmText, string cancelText)
    {
        Title = title;
        Width = 480;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        if (confirmText is not null)
        {
            var ok = new Button { Content = confirmText, IsDefault = true, Classes = { "accent" } };
            ok.Click += (_, _) => Close(true);
            buttons.Children.Add(ok);
        }

        var cancel = new Button { Content = cancelText, IsCancel = true, IsDefault = confirmText is null };
        cancel.Click += (_, _) => Close(false);
        buttons.Children.Add(cancel);

        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 20,
            Children =
            {
                new SelectableTextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                buttons,
            },
        };
    }

    public static Task ShowAsync(Window owner, string title, string message) =>
        new MessageWindow(title, message, null, Services.Loc.T("OK")).ShowDialog<bool>(owner);

    public static Task<bool> ConfirmAsync(Window owner, string title, string message, string confirmText, string? cancelText = null) =>
        new MessageWindow(title, message, confirmText, cancelText ?? Services.Loc.T("Cancel")).ShowDialog<bool>(owner);
}
