using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Cantibeam.App.Services;
using Cantibeam.Core.Lyrics;

namespace Cantibeam.App.Controls;

/// <summary>
/// Bold, italic, underline and colour buttons for a text box: they put tags such as {b}...{/b} around the selected
/// text, which the slides show formatted. In the text box Ctrl+B, Ctrl+I and Ctrl+U do the same. The buttons do not
/// take the focus, so the text box keeps its selection.
/// </summary>
public sealed class FormatBar : StackPanel
{
    public static readonly StyledProperty<TextBox?> TargetProperty = AvaloniaProperty.Register<FormatBar, TextBox?>(nameof(Target));


    public FormatBar()
    {
        Orientation = Orientation.Horizontal;
        Spacing = 4;
        Children.Add(Tool("B", Loc.T("Bold"), "{b}", "{/b}", FontWeight.Bold, FontStyle.Normal));
        Children.Add(Tool("I", Loc.T("Italic"), "{i}", "{/i}", FontWeight.SemiBold, FontStyle.Italic));
        Children.Add(Tool("U", Loc.T("Underline"), "{u}", "{/u}", FontWeight.Normal, FontStyle.Normal));
        var palette = new WrapPanel { MaxWidth = 200 };
        var flyout = new Flyout { Content = palette, Placement = PlacementMode.Bottom };
        (string Name, string Label)[] colors =
        [
            ("red", Loc.T("Red")), ("orange", Loc.T("Orange")), ("yellow", Loc.T("Yellow")), ("green", Loc.T("Green")), ("blue", Loc.T("Blue")),
            ("purple", Loc.T("Purple")), ("pink", Loc.T("Pink")), ("white", Loc.T("White")), ("gray", Loc.T("Gray")),
        ];
        foreach (var (name, label) in colors)
        {
            var color = InlineFormat.Parse($"{{color:{name}}}x").Spans[0].Color!.Value;
            var swatch = new Button
            {
                Width = 28,
                Height = 28,
                Margin = new Thickness(2),
                Background = new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B)),
                Tag = name,
                Focusable = false,
            };
            ToolTip.SetTip(swatch, label);
            Avalonia.Automation.AutomationProperties.SetName(swatch, label);
            swatch.Click += (_, _) =>
            {
                flyout.Hide();
                Apply($"{{color:{name}}}", "{/color}");
            };
            palette.Children.Add(swatch);
        }

        var colour = new Button { Content = new TextBlock { Text = "A", Foreground = Brushes.OrangeRed, FontWeight = FontWeight.Bold, FontSize = 15 }, Flyout = flyout, MinWidth = 32, Focusable = false };
        ToolTip.SetTip(colour, Loc.T("Colour"));
        Avalonia.Automation.AutomationProperties.SetName(colour, Loc.T("Colour"));
        Children.Add(colour);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TargetProperty)
        {
            if (change.OldValue is TextBox old)
            {
                old.KeyDown -= OnTargetKeyDown;
            }

            if (change.NewValue is TextBox box)
            {
                box.KeyDown += OnTargetKeyDown;
            }
        }
    }

    private void OnTargetKeyDown(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (e.KeyModifiers != Avalonia.Input.KeyModifiers.Control)
        {
            return;
        }

        (string Open, string Close)? tags = e.Key switch
        {
            Avalonia.Input.Key.B => ("{b}", "{/b}"),
            Avalonia.Input.Key.I => ("{i}", "{/i}"),
            Avalonia.Input.Key.U => ("{u}", "{/u}"),
            _ => null,
        };
        if (tags is { } t)
        {
            Apply(t.Open, t.Close);
            e.Handled = true;
        }
    }

    /// <summary>The text box the buttons format.</summary>
    public TextBox? Target
    {
        get => GetValue(TargetProperty);
        set => SetValue(TargetProperty, value);
    }

    /// <summary>Puts the tags around the selection of the text box; for the buttons and tests.</summary>
    public void Apply(string open, string close)
    {
        if (Target is not { } box)
        {
            return;
        }

        var (text, start, end) = InlineFormat.Wrap(box.Text, box.SelectionStart, box.SelectionEnd, open, close);
        box.Text = text;
        box.SelectionStart = start;
        box.SelectionEnd = end;
        box.Focus();
    }

    private Button Tool(string letter, string name, string open, string close, FontWeight weight, FontStyle style)
    {
        var text = new TextBlock { Text = letter, FontWeight = weight, FontStyle = style, FontSize = 15 };

        // A sans-serif italic I is a thin slanted stroke; a serif one reads as a letter.
        if (style == FontStyle.Italic)
        {
            text.FontFamily = new FontFamily("Georgia, Times New Roman, DejaVu Serif, serif");
            text.FontSize = 17;
        }

        if (letter == "U")
        {
            text.TextDecorations = TextDecorations.Underline;
        }

        var button = new Button { Content = text, MinWidth = 32, HorizontalContentAlignment = HorizontalAlignment.Center, Focusable = false };
        ToolTip.SetTip(button, name);
        Avalonia.Automation.AutomationProperties.SetName(button, name);
        button.Click += (_, _) => Apply(open, close);
        return button;
    }
}
