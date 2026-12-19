using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Cantibeam.App.ViewModels;
using Cantibeam.Core.Schedules;

namespace Cantibeam.App.Controls;

/// <summary>
/// Lies over the slide in the slide editor: shows what is selected, and selects, moves and sizes with the mouse or
/// the arrow keys (with Shift: size). Edges and middles near the edge or middle of the screen stick to it.
/// </summary>
public sealed class DesignCanvas : Control
{
    private const double HandleSize = 10;
    private const double StickPercent = 0.8;

    // The corner or edge being dragged: -1, 0 or 1 for each direction; both 0 moves the element.
    private (int X, int Y)? _grip;
    private Point _from;
    private DesignElement? _start;

    public DesignCanvas()
    {
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.Arrow);
    }

    private DesignViewModel? Editor => DataContext as DesignViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (Editor is { } editor)
        {
            editor.PropertyChanged += OnEditorChanged;
        }

        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (Editor is { } editor)
        {
            editor.PropertyChanged -= OnEditorChanged;
        }

        base.OnDetachedFromVisualTree(e);
    }

    private void OnEditorChanged(object? sender, PropertyChangedEventArgs e) => InvalidateVisual();

    private Rect Box(DesignElement e) =>
        new(e.X / 100 * Bounds.Width, e.Y / 100 * Bounds.Height, e.Width / 100 * Bounds.Width, e.Height / 100 * Bounds.Height);

    public override void Render(DrawingContext context)
    {
        // Filled, so the whole area takes the mouse.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (Editor is not { } editor)
        {
            return;
        }

        var faint = new Pen(new SolidColorBrush(Color.FromArgb(110, 128, 128, 128)), 1, new DashStyle([4, 4], 0));
        foreach (var element in editor.Page.Elements)
        {
            context.DrawRectangle(faint, Box(element));
        }

        if (editor.Selected is not { } selected)
        {
            return;
        }

        var box = Box(selected);
        var pen = new Pen(Brushes.DodgerBlue, 2);
        context.DrawRectangle(pen, box);
        foreach (var (_, handle) in Handles(box))
        {
            context.DrawRectangle(Brushes.White, pen, handle);
        }
    }

    private static IEnumerable<((int X, int Y) Grip, Rect Box)> Handles(Rect box)
    {
        for (var y = -1; y <= 1; y++)
        {
            for (var x = -1; x <= 1; x++)
            {
                if ((x, y) != (0, 0))
                {
                    yield return ((x, y), new Rect(box.Center.X + x * box.Width / 2 - HandleSize / 2, box.Center.Y + y * box.Height / 2 - HandleSize / 2, HandleSize, HandleSize));
                }
            }
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        if (Editor is not { } editor || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        Press(editor, e.GetPosition(this));
        if (_grip is not null)
        {
            e.Pointer.Capture(this);
        }

        e.Handled = true;
    }

    private void Press(DesignViewModel editor, Point at)
    {
        _grip = null;
        _from = at;
        if (editor.Selected is { } selected)
        {
            foreach (var (grip, box) in Handles(Box(selected)))
            {
                if (box.Inflate(3).Contains(at))
                {
                    (_grip, _start) = (grip, selected);
                    return;
                }
            }
        }

        // The front one under the mouse; a thin line is easier to hit with some room around it.
        var elements = editor.Page.Elements;
        var hit = elements.Count - 1;
        while (hit >= 0 && !Box(elements[hit]).Inflate(elements[hit].Kind == DesignKind.Line ? 6 : 0).Contains(at))
        {
            hit--;
        }

        editor.ElementIndex = hit;
        if (hit >= 0)
        {
            (_grip, _start) = ((0, 0), elements[hit]);
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var at = e.GetPosition(this);
        if (_grip is { } grip && _start is { } start && Editor is { } editor && Bounds.Width > 0)
        {
            var dx = (at.X - _from.X) / Bounds.Width * 100;
            var dy = (at.Y - _from.Y) / Bounds.Height * 100;
            editor.Change("drag", _ => Drag(start, grip, dx, dy));
        }
        else if (Editor?.Selected is { } selected)
        {
            var over = Handles(Box(selected)).Where(h => h.Box.Inflate(3).Contains(at)).Select(h => ((int X, int Y)?)h.Grip).FirstOrDefault();
            Cursor = new Cursor(over switch
            {
                null => StandardCursorType.Arrow,
                (0, _) => StandardCursorType.SizeNorthSouth,
                (_, 0) => StandardCursorType.SizeWestEast,
                { } g when g.X == g.Y => StandardCursorType.TopLeftCorner,
                _ => StandardCursorType.TopRightCorner,
            });
        }
    }

    /// <summary>Where <paramref name="e"/> goes when it is dragged by <paramref name="grip"/> over a distance in percent.</summary>
    public static DesignElement Drag(DesignElement e, (int X, int Y) grip, double dx, double dy)
    {
        ArgumentNullException.ThrowIfNull(e);
        var (x, width) = Along(e.X, e.Width, grip.X, dx, grip == (0, 0));
        var (y, height) = Along(e.Y, e.Height, grip.Y, dy, grip == (0, 0));
        return e with { X = x, Y = y, Width = width, Height = height };
    }

    private static (double Start, double Size) Along(double start, double size, int grip, double by, bool move)
    {
        if (move)
        {
            var at = Math.Clamp(start + by, 0, 100 - size);
            return (Math.Abs(at + size / 2 - 50) < StickPercent ? 50 - size / 2 : at < StickPercent ? 0 : at + size > 100 - StickPercent ? 100 - size : at, size);
        }

        var end = start + size;
        if (grip < 0)
        {
            var at = Math.Clamp(Stick(start + by), 0, end - DesignElement.MinSize);
            return (at, end - at);
        }

        return grip > 0 ? (start, Math.Clamp(Stick(end + by), start + DesignElement.MinSize, 100) - start) : (start, size);
    }

    private static double Stick(double edge) => new[] { 0.0, 50, 100 }.Where(s => Math.Abs(s - edge) < StickPercent).DefaultIfEmpty(edge).First();

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        EndDrag();
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        EndDrag();
    }

    private void EndDrag()
    {
        if (_grip is not null)
        {
            (_grip, _start) = (null, null);
            Editor?.EndChange();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || Editor is not { } editor)
        {
            return;
        }

        var (dx, dy) = e.Key switch
        {
            Key.Left => (-1, 0),
            Key.Right => (1, 0),
            Key.Up => (0, -1),
            Key.Down => (0, 1),
            _ => (0, 0),
        };
        if ((dx, dy) != (0, 0) && editor.Selected is not null)
        {
            var size = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            editor.Change(size ? "keysize" : "keymove", s => size ? s with { Width = s.Width + dx, Height = s.Height + dy } : s with { X = s.X + dx, Y = s.Y + dy });
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && editor.DeleteCommand.CanExecute(null))
        {
            editor.DeleteCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Tab && e.KeyModifiers == KeyModifiers.Control && editor.Page.Elements.Count > 0)
        {
            editor.ElementIndex = (editor.ElementIndex + 1) % editor.Page.Elements.Count;
            e.Handled = true;
        }
    }
}
