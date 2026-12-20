using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Cantibeam.App.Services;

namespace Cantibeam.App.Controls;

/// <summary>
/// The notes of a slide for the operator, see-through at the bottom of the preview or live picture. It takes less than half
/// of the picture and scrolls when there is more; a click folds it into a small button, which shows that there are notes.
/// </summary>
public sealed class NotesBox : Panel
{
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<NotesBox, string?>(nameof(Text));

    public static readonly StyledProperty<bool> IsOpenProperty = AvaloniaProperty.Register<NotesBox, bool>(nameof(IsOpen), true, defaultBindingMode: BindingMode.TwoWay);

    private readonly TextBlock _text = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.White, FontSize = 13, Margin = new Thickness(10, 6, 4, 6) };
    private readonly ScrollViewer _scroll;
    private readonly Border _open;
    private readonly Button _show;

    public NotesBox()
    {
        VerticalAlignment = VerticalAlignment.Bottom;
        _scroll = new ScrollViewer { Content = _text };
        var hide = IconButton("Icon.Down", Loc.T("Hide the notes"));
        hide.VerticalAlignment = VerticalAlignment.Top;
        hide.Click += (_, _) => IsOpen = false;
        DockPanel.SetDock(hide, Dock.Right);
        _open = new Border { Background = new SolidColorBrush(Color.FromArgb(0xD0, 0x10, 0x14, 0x1C)), Child = new DockPanel { Children = { hide, _scroll } } };
        _show = IconButton("Icon.Note", Loc.T("Show the notes of this slide"));
        _show.Background = new SolidColorBrush(Color.FromArgb(0xD0, 0x10, 0x14, 0x1C));
        _show.HorizontalAlignment = HorizontalAlignment.Right;
        _show.VerticalAlignment = VerticalAlignment.Bottom;
        _show.Margin = new Thickness(6);
        _show.Click += (_, _) => IsOpen = true;
        Children.Add(_open);
        Children.Add(_show);
        Refresh();
    }

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public bool IsOpen
    {
        get => GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty || change.Property == IsOpenProperty)
        {
            Refresh();
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        // The picture under it is 16:9, or less high when the operator made it smaller.
        var picture = Math.Min(availableSize.Height, double.IsInfinity(availableSize.Width) ? double.PositiveInfinity : availableSize.Width * 9 / 16);
        return base.MeasureOverride(availableSize.WithHeight(double.IsInfinity(picture) ? availableSize.Height : picture * 0.45));
    }

    private void Refresh()
    {
        var has = !string.IsNullOrWhiteSpace(Text);
        IsVisible = has;
        _text.Text = Text;
        _scroll.Offset = default;
        _open.IsVisible = IsOpen;
        _show.IsVisible = !IsOpen;
    }

    private static Button IconButton(string icon, string name)
    {
        var picture = new PathIcon { Width = 12, Height = 12, Foreground = Brushes.White };
        if (Application.Current?.TryFindResource(icon, out var data) == true)
        {
            picture.Data = (Geometry)data!;
        }

        var button = new Button { Content = picture, Padding = new Thickness(6), Background = Brushes.Transparent, BorderThickness = default, Focusable = false };
        ToolTip.SetTip(button, name);
        AutomationProperties.SetName(button, name);
        return button;
    }
}
