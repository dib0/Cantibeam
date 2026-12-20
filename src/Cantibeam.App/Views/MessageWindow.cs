using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Cantibeam.App.Views;

/// <summary>A small message or question, answered with one of its buttons.</summary>
public sealed class MessageWindow : Window
{
    // The first button is the default (Enter), the last one also answers to Esc.
    private MessageWindow(string title, string message, params (string Text, object Answer)[] answers)
    {
        Title = title;
        Width = 480;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        for (var i = 0; i < answers.Length; i++)
        {
            var (text, answer) = answers[i];
            var button = new Button { Content = text, IsDefault = i == 0, IsCancel = i == answers.Length - 1 };
            if (i == 0 && answers.Length > 1)
            {
                button.Classes.Add("accent");
            }

            button.Click += (_, _) => Close(answer);
            buttons.Children.Add(button);
        }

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
        new MessageWindow(title, message, (Services.Loc.T("OK"), false)).ShowDialog<bool>(owner);

    public static Task<bool> ConfirmAsync(Window owner, string title, string message, string confirmText, string? cancelText = null) =>
        new MessageWindow(title, message, (confirmText, true), (cancelText ?? Services.Loc.T("Cancel"), false)).ShowDialog<bool>(owner);

    public static Task<Services.UnsavedChoice> AskToSaveAsync(Window owner, string title, string message) =>
        new MessageWindow(title, message,
            (Services.Loc.T("Save"), Services.UnsavedChoice.Save),
            (Services.Loc.T("Don't save"), Services.UnsavedChoice.Discard),
            (Services.Loc.T("Cancel"), Services.UnsavedChoice.Cancel)).ShowDialog<Services.UnsavedChoice>(owner);
}
