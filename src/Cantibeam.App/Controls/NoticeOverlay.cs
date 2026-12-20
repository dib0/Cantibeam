using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Settings;

namespace Cantibeam.App.Controls;

/// <summary>
/// Scrolls the current notice right to left in a band along the bottom of the projector (or the
/// middle or top, as chosen in the options), over whatever is live. Each pass ends when the text has left the screen; the board then moves on.
/// </summary>
public sealed class NoticeOverlay : Control
{
    public static readonly StyledProperty<NoticeBoard?> BoardProperty = AvaloniaProperty.Register<NoticeOverlay, NoticeBoard?>(nameof(Board));
    public static readonly StyledProperty<NoticePosition> PositionProperty = AvaloniaProperty.Register<NoticeOverlay, NoticePosition>(nameof(Position));

    private const double DesignHeight = 1080;
    private const double PixelsPerSecond = 220;  // at 1080p
    private Notice? _shown;
    private DateTime _passStart;
    private FormattedText? _text;
    private double _textScale;
    private Notice? _pendingCompletion;

    static NoticeOverlay()
    {
        AffectsRender<NoticeOverlay>(PositionProperty);
    }

    public NoticeOverlay()
    {
        IsHitTestVisible = false;
    }

    public NoticeBoard? Board { get => GetValue(BoardProperty); set => SetValue(BoardProperty, value); }

    public NoticePosition Position { get => GetValue(PositionProperty); set => SetValue(PositionProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoardProperty)
        {
            if (change.OldValue is NoticeBoard old)
            {
                old.Changed -= OnBoardChanged;
            }

            if (change.NewValue is NoticeBoard board && VisualRoot is not null)
            {
                board.Changed += OnBoardChanged;
            }

            InvalidateVisual();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (Board is { } board)
        {
            board.Changed -= OnBoardChanged;
            board.Changed += OnBoardChanged;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (Board is { } board)
        {
            board.Changed -= OnBoardChanged;
        }

        base.OnDetachedFromVisualTree(e);
    }

    // Posted rather than direct: Changed can be raised from another thread (remote, MCP) or while
    // a render pass is running, and InvalidateVisual is allowed in neither.
    private void OnBoardChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(InvalidateVisual);

    public override void Render(DrawingContext context)
    {
        var notice = Board?.Current;
        var bounds = Bounds;
        if (notice is null || bounds.Width < 1 || bounds.Height < 1)
        {
            _shown = null;
            _text = null;
            return;
        }

        var scale = bounds.Height / DesignHeight;
        if (!ReferenceEquals(notice, _shown) || _text is null || Math.Abs(_textScale - scale) > 0.001)
        {
            if (!ReferenceEquals(notice, _shown))
            {
                _passStart = DateTime.UtcNow;
            }

            _shown = notice;
            _textScale = scale;
            _text = new FormattedText(notice.Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface("Inter", FontStyle.Normal, FontWeight.SemiBold), 52 * scale, Brushes.White);
        }

        var band = _text.Height * 1.5;
        var top = Position switch
        {
            NoticePosition.Top => 0,
            NoticePosition.Middle => (bounds.Height - band) / 2,
            _ => bounds.Height - band,
        };
        context.FillRectangle(new SolidColorBrush(Color.FromArgb(0xD0, 0, 0, 0)), new Rect(0, top, bounds.Width, band));

        var travelled = (DateTime.UtcNow - _passStart).TotalSeconds * PixelsPerSecond * scale;
        var x = bounds.Width - travelled;
        if (x + _text.WidthIncludingTrailingWhitespace < 0)
        {
            // One pass done: the board removes the notice or moves to the next, then we start again.
            // CompletePass raises Board.Changed, which invalidates this control; that is not allowed
            // during the render pass, so it runs on the dispatcher after this frame.
            if (!ReferenceEquals(notice, _pendingCompletion))
            {
                _pendingCompletion = notice;
                var board = Board;
                Dispatcher.UIThread.Post(() =>
                {
                    _pendingCompletion = null;
                    _shown = null;
                    board?.CompletePass(notice);
                    InvalidateVisual();
                });
            }

            return;
        }

        using (context.PushClip(new Rect(0, top, bounds.Width, band)))
        {
            context.DrawText(_text, new Point(x, top + (band - _text.Height) / 2));
        }

        TopLevel.GetTopLevel(this)?.RequestAnimationFrame(_ => InvalidateVisual());
    }
}
