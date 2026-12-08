using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Cantibeam.App.Tests.Controls;

/// <summary>Shows a control in a headless window and reads back the pixels Skia drew.</summary>
internal sealed class Render : IDisposable
{
    public Render(Control control, int width = 320, int height = 180)
    {
        Window = new Window { Width = width, Height = height, Content = control };
        Window.Show();
        UI.Pump();
    }

    public Window Window { get; }

    public WriteableBitmap Capture()
    {
        UI.Pump();
        return Window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Nothing was rendered.");
    }

    public static Color Pixel(WriteableBitmap bitmap, int x, int y)
    {
        using var buffer = bitmap.Lock();
        unsafe
        {
            var p = (byte*)buffer.Address + y * buffer.RowBytes + x * 4;
            return buffer.Format == Avalonia.Platform.PixelFormat.Rgba8888
                ? Color.FromArgb(p[3], p[0], p[1], p[2])
                : Color.FromArgb(p[3], p[2], p[1], p[0]);
        }
    }

    /// <summary>How many pixels differ from <paramref name="background"/>: a rough measure of what was drawn.</summary>
    public static int CountNot(WriteableBitmap bitmap, Color background)
    {
        var count = 0;
        var size = bitmap.PixelSize;
        for (var y = 0; y < size.Height; y += 2)
        {
            for (var x = 0; x < size.Width; x += 2)
            {
                var c = Pixel(bitmap, x, y);
                if (Math.Abs(c.R - background.R) + Math.Abs(c.G - background.G) + Math.Abs(c.B - background.B) > 30)
                {
                    count++;
                }
            }
        }

        return count;
    }

    public void Dispose() => Window.Close();
}
