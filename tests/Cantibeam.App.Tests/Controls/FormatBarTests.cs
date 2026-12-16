using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input.Raw;
using Avalonia.Input;
using Avalonia.Interactivity;
using Cantibeam.App.Controls;

namespace Cantibeam.App.Tests.Controls;

public sealed class FormatBarTests
{
    [Fact]
    public Task The_buttons_and_Ctrl_B_I_U_put_tags_around_the_selection() => UI.Run(() =>
    {
        var box = new TextBox { Text = "Amazing grace", AcceptsReturn = true };
        var bar = new FormatBar { Target = box };
        using var render = new Render(new StackPanel { Children = { bar, box } }, 600, 200);
        box.Focus();
        box.SelectionStart = 0;
        box.SelectionEnd = 7;

        var buttons = bar.Children.OfType<Button>().ToList();
        Assert.All(buttons, b => Assert.False(b.Focusable));
        buttons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("{b}Amazing{/b} grace", box.Text);
        Assert.Equal((3, 10), (box.SelectionStart, box.SelectionEnd));

        render.Window.KeyPress(Key.I, RawInputModifiers.Control, PhysicalKey.None, null);
        UI.Pump();
        Assert.Equal("{b}{i}Amazing{/i}{/b} grace", box.Text);
        render.Window.KeyPress(Key.U, RawInputModifiers.Control, PhysicalKey.None, null);
        render.Window.KeyPress(Key.B, RawInputModifiers.None, PhysicalKey.None, null); // plain B is typing
        UI.Pump();
        Assert.StartsWith("{b}{i}{u}", box.Text, StringComparison.Ordinal);

        // The colour button opens swatches; a swatch colours the selection.
        box.SelectionStart = box.Text!.Length - 5;
        box.SelectionEnd = box.Text.Length;
        var colour = buttons[^1];
        colour.Flyout!.ShowAt(colour);
        UI.Pump();
        var swatches = ((Flyout)colour.Flyout).Content as WrapPanel;
        var red = swatches!.Children.OfType<Button>().First(b => (string?)b.Tag == "red");
        red.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.EndsWith("{color:red}grace{/color}", box.Text, StringComparison.Ordinal);

        // Without a text box the buttons do nothing; another text box takes over the keys.
        var other = new TextBox { Text = "x" };
        bar.Target = other;
        box.Text = "y";
        bar.Target = null;
        buttons[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("y", box.Text);
        Assert.Equal("x", other.Text);
    });
}
