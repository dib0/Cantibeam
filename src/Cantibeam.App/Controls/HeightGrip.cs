using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Cantibeam.App.Controls;

/// <summary>
/// The handle under a picture that makes it smaller or larger: drag it up and down, use the arrow keys, or double-click
/// it for the full width again. It limits the height of <see cref="Target"/>; the picture keeps its shape.
/// </summary>
public sealed class HeightGrip : Border
{
    public static readonly StyledProperty<Control?> TargetProperty = AvaloniaProperty.Register<HeightGrip, Control?>(nameof(Target));

    /// <summary>The height chosen; 0 is as large as the width allows.</summary>
    public static readonly StyledProperty<double> ValueProperty =
        AvaloniaProperty.Register<HeightGrip, double>(nameof(Value), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    /// <summary>The smallest picture that still shows anything.</summary>
    public const double Smallest = 80;

    private const double KeyStep = 20;
    private const double Shape = 16.0 / 9;
    private (double Pointer, double Height)? _drag;

    public HeightGrip()
    {
        Height = 12;
        Background = Brushes.Transparent; // So the whole strip can be grabbed, not just the line.
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.SizeNorthSouth);
        Child = new Border { Width = 48, Height = 4, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        Child.Classes.Add("grip");
    }

    public Control? Target { get => GetValue(TargetProperty); set => SetValue(TargetProperty, value); }

    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

    /// <summary>The height at which the picture is as wide as its panel.</summary>
    private double Full => Math.Max(Smallest, Bounds.Width / Shape);

    protected override AutomationPeer OnCreateAutomationPeer() => new ControlAutomationPeer(this);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ValueProperty || change.Property == TargetProperty)
        {
            Target?.MaxHeight = Value > 0 ? Math.Max(Smallest, Value) : double.PositiveInfinity;
        }
    }

    /// <summary>Sets the height, or the full width again when it would be at least as large as that.</summary>
    private void Resize(double height) => Value = height >= Full - 1 ? 0 : Math.Max(Smallest, height);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || Target is not { } target)
        {
            return;
        }

        e.Handled = true;
        if (e.ClickCount == 2)
        {
            Value = 0;
            return;
        }

        // Measured against the window: the grip itself moves with the picture.
        _drag = (e.GetPosition(null).Y, target.Bounds.Height);
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_drag is { } drag)
        {
            Resize(drag.Height + e.GetPosition(null).Y - drag.Pointer);
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _drag = null;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _drag = null;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (Target is { } target && e.Key is Key.Up or Key.Down)
        {
            Resize(target.Bounds.Height + (e.Key == Key.Up ? -KeyStep : KeyStep));
            e.Handled = true;
        }
    }
}
