using Avalonia.Media;
using Cantibeam.App.Controls;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Settings;

namespace Cantibeam.App.Tests.Controls;

public sealed class NoticeOverlayTests
{
    [Fact]
    public Task The_notice_scrolls_where_the_options_say() => UI.Run(() =>
    {
        var overlay = new NoticeOverlay();
        using var render = new Render(overlay, 200, 120);
        var empty = render.Capture();
        var board = new NoticeBoard();
        overlay.Board = board;
        board.Add("Car with lights on", 0);
        foreach (var (position, at) in new[] { (NoticePosition.Bottom, 117), (NoticePosition.Middle, 60), (NoticePosition.Top, 2) })
        {
            overlay.Position = position;
            UI.Pump();
            var frame = render.Capture();
            foreach (var y in (ReadOnlySpan<int>)[2, 60, 117])
            {
                Assert.Equal(y == at, Render.Pixel(empty, 198, y) != Render.Pixel(frame, 198, y));
            }
        }
    });

    [Fact]
    public Task A_notice_scrolls_along_the_bottom_until_its_passes_are_done() => UI.Run(async () =>
    {
        var board = new NoticeBoard();
        var overlay = new NoticeOverlay();
        Assert.False(overlay.IsHitTestVisible);
        using var render = new Render(overlay, 200, 120);

        // Nothing to show: fully transparent over the window background.
        var empty = render.Capture();
        overlay.Board = board;
        var notice = board.Add("Car with lights on", 1);
        UI.Pump();
        var frame = render.Capture();
        Assert.NotEqual(Render.Pixel(empty, 100, 115), Render.Pixel(frame, 100, 115));
        Assert.Equal(Render.Pixel(empty, 100, 10), Render.Pixel(frame, 100, 10));

        // At 220 px a second at 1080p, a short notice crosses a small window quickly.
        await UI.WaitFor(() =>
        {
            render.Capture();
            return board.Current is null;
        }, timeoutMs: 20000, what: "the notice to finish its pass");
        Assert.Equal(1, notice.Passes);
        Assert.Empty(board.Notices);

        // Moving the overlay out of and into a window keeps listening to the board.
        render.Window.Content = null;
        render.Window.Content = overlay;
        board.Add("Again", 0);
        UI.Pump();
        Assert.NotEqual(Render.Pixel(empty, 100, 115), Render.Pixel(render.Capture(), 100, 115));
        overlay.Board = null;
        Assert.Equal(Render.Pixel(empty, 100, 115), Render.Pixel(render.Capture(), 100, 115));
        render.Window.Height = 240;
        overlay.Board = board;
        render.Capture();
        Assert.NotEqual(default(Color), Render.Pixel(render.Capture(), 1, 1));
    });
}
