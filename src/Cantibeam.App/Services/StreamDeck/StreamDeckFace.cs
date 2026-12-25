using SkiaSharp;

namespace Cantibeam.App.Services.StreamDeck;

/// <summary>The colour of a key: what it shows about the live screen.</summary>
public enum StreamDeckTone
{
    /// <summary>Nothing assigned: a dark key.</summary>
    Off,

    Normal,

    /// <summary>The key cannot do anything now, such as an item number past the end of the schedule.</summary>
    Dim,

    /// <summary>Black screen is on.</summary>
    Black,

    /// <summary>Hide content is on, or a stage message is showing.</summary>
    Warning,

    /// <summary>The logo is showing.</summary>
    Logo,

    /// <summary>This item is live.</summary>
    Live,
}

/// <summary>The symbols a key can show.</summary>
public enum StreamDeckIcon
{
    None,
    Previous,
    Next,
    PreviousItem,
    NextItem,
    Black,
    HideText,
    HideBackground,
    HideNotices,
    Logo,
    Clear,
    Message,
    ClearMessage,
}

/// <summary>
/// What one key shows: a symbol or big text (a section key, an item number) above a label, on a coloured
/// background. Equal faces need no new picture.
/// </summary>
public sealed record StreamDeckFace(StreamDeckIcon Icon, string Label, string? Big, StreamDeckTone Tone)
{
    public static readonly StreamDeckFace Blank = new(StreamDeckIcon.None, string.Empty, null, StreamDeckTone.Off);

    /// <summary>The key's picture as JPEG, <paramref name="size"/> pixels square and turned upside down, as the device wants it.</summary>
    public byte[] Render(int size)
    {
        using var surface = SKSurface.Create(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul));
        var canvas = surface.Canvas;
        canvas.Clear(Background(Tone));

        // The keys show their picture turned half a turn.
        canvas.Translate(size, size);
        canvas.RotateDegrees(180);

        var scale = size / 72f;
        using var ink = new SKPaint { Color = Tone == StreamDeckTone.Dim ? new SKColor(110, 110, 110) : SKColors.White, IsAntialias = true, Style = SKPaintStyle.Fill };
        var hasLabel = Label.Length > 0;
        var top = hasLabel ? 6 * scale : 14 * scale;
        var iconBox = SKRect.Create(size * 0.28f, top, size * 0.44f, size * 0.44f);
        if (Big is { Length: > 0 } big)
        {
            DrawCentred(canvas, big, new SKRect(4 * scale, top - 2 * scale, size - 4 * scale, top + 34 * scale), 30 * scale, ink, bold: true);
        }
        else if (Icon != StreamDeckIcon.None)
        {
            DrawIcon(canvas, Icon, iconBox, ink, Background(Tone));
        }

        if (hasLabel)
        {
            DrawLabel(canvas, Label, new SKRect(3 * scale, 40 * scale, size - 3 * scale, size - 3 * scale), 12 * scale, ink);
        }

        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 92);
        return data.ToArray();
    }

    private static SKColor Background(StreamDeckTone tone) => tone switch
    {
        StreamDeckTone.Off => SKColors.Black,
        StreamDeckTone.Dim => new SKColor(24, 24, 26),
        StreamDeckTone.Black => new SKColor(176, 0, 32),
        StreamDeckTone.Warning => new SKColor(196, 120, 0),
        StreamDeckTone.Logo => new SKColor(30, 90, 200),
        StreamDeckTone.Live => new SKColor(30, 127, 60),
        _ => new SKColor(40, 44, 52),
    };

    private static void DrawIcon(SKCanvas canvas, StreamDeckIcon icon, SKRect box, SKPaint ink, SKColor background)
    {
        float l = box.Left, t = box.Top, r = box.Right, b = box.Bottom, w = box.Width, h = box.Height, cx = box.MidX, cy = box.MidY;
        using var stroke = new SKPaint { Color = ink.Color, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = w / 9, StrokeCap = SKStrokeCap.Round };
        switch (icon)
        {
            case StreamDeckIcon.Previous:
                Triangle(canvas, ink, r - w * 0.1f, t, r - w * 0.1f, b, l + w * 0.1f, cy);
                break;
            case StreamDeckIcon.Next:
                Triangle(canvas, ink, l + w * 0.1f, t, l + w * 0.1f, b, r - w * 0.1f, cy);
                break;
            case StreamDeckIcon.PreviousItem:
                canvas.DrawRect(l, t, w * 0.12f, h, ink);
                Triangle(canvas, ink, cx, t, cx, b, l + w * 0.14f, cy);
                Triangle(canvas, ink, r, t, r, b, cx, cy);
                break;
            case StreamDeckIcon.NextItem:
                Triangle(canvas, ink, l, t, l, b, cx, cy);
                Triangle(canvas, ink, cx, t, cx, b, r - w * 0.14f, cy);
                canvas.DrawRect(r - w * 0.12f, t, w * 0.12f, h, ink);
                break;
            case StreamDeckIcon.Black:
                canvas.DrawRect(box, stroke);
                using (var fill = new SKPaint { Color = SKColors.Black, IsAntialias = true })
                {
                    canvas.DrawRect(SKRect.Inflate(box, -w / 6, -h / 6), fill);
                }

                break;
            case StreamDeckIcon.HideText:
                canvas.DrawLine(l + w * 0.15f, t + h * 0.15f, r - w * 0.15f, t + h * 0.15f, stroke);
                canvas.DrawLine(cx, t + h * 0.15f, cx, b - h * 0.1f, stroke);
                using (var cross = new SKPaint { Color = ink.Color, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = w / 12, StrokeCap = SKStrokeCap.Round })
                {
                    using var gap = new SKPaint { Color = background, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = w / 5 };
                    canvas.DrawLine(l, b, r, t, gap);
                    canvas.DrawLine(l, b, r, t, cross);
                }

                break;
            case StreamDeckIcon.HideBackground:
                canvas.DrawRect(box, stroke);
                Triangle(canvas, ink, l + w * 0.2f, b - h * 0.2f, cx, cy - h * 0.05f, r - w * 0.2f, b - h * 0.2f);
                using (var gap = new SKPaint { Color = background, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = w / 5 })
                {
                    canvas.DrawLine(l, t, r, b, gap);
                }

                canvas.DrawLine(l, t, r, b, stroke);
                break;
            case StreamDeckIcon.HideNotices:
                canvas.DrawRoundRect(new SKRect(l, t, r, b - h * 0.25f), w * 0.15f, h * 0.15f, stroke);
                Triangle(canvas, ink, l + w * 0.2f, b - h * 0.3f, l + w * 0.45f, b - h * 0.3f, l + w * 0.2f, b);
                using (var gap = new SKPaint { Color = background, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = w / 5 })
                {
                    canvas.DrawLine(l, t, r, b, gap);
                }

                canvas.DrawLine(l, t, r, b, stroke);
                break;
            case StreamDeckIcon.Logo:
                canvas.DrawCircle(cx, cy, w * 0.45f, stroke);
                canvas.DrawCircle(cx, cy, w * 0.18f, ink);
                break;
            case StreamDeckIcon.Clear:
                canvas.DrawLine(l + w * 0.12f, t + h * 0.12f, r - w * 0.12f, b - h * 0.12f, stroke);
                canvas.DrawLine(r - w * 0.12f, t + h * 0.12f, l + w * 0.12f, b - h * 0.12f, stroke);
                break;
            case StreamDeckIcon.Message:
            case StreamDeckIcon.ClearMessage:
                canvas.DrawRoundRect(new SKRect(l, t, r, b - h * 0.25f), w * 0.15f, h * 0.15f, stroke);
                Triangle(canvas, ink, l + w * 0.2f, b - h * 0.3f, l + w * 0.45f, b - h * 0.3f, l + w * 0.2f, b);
                if (icon == StreamDeckIcon.ClearMessage)
                {
                    canvas.DrawLine(cx - w * 0.15f, t + h * 0.15f, cx + w * 0.15f, b - h * 0.4f, stroke);
                    canvas.DrawLine(cx + w * 0.15f, t + h * 0.15f, cx - w * 0.15f, b - h * 0.4f, stroke);
                }

                break;
        }
    }

    private static void Triangle(SKCanvas canvas, SKPaint ink, float x1, float y1, float x2, float y2, float x3, float y3)
    {
        using var path = new SKPath();
        path.MoveTo(x1, y1);
        path.LineTo(x2, y2);
        path.LineTo(x3, y3);
        path.Close();
        canvas.DrawPath(path, ink);
    }

    private static void DrawCentred(SKCanvas canvas, string text, SKRect box, float size, SKPaint ink, bool bold)
    {
        using var font = new SKFont(SKTypeface.FromFamilyName(null, bold ? SKFontStyle.Bold : SKFontStyle.Normal), size);
        while (font.Size > 8 && font.MeasureText(text) > box.Width)
        {
            font.Size -= 1;
        }

        font.GetFontMetrics(out var metrics);
        var baseline = box.MidY - (metrics.Ascent + metrics.Descent) / 2;
        canvas.DrawText(text, box.MidX, baseline, SKTextAlign.Center, font, ink);
    }

    /// <summary>The label on up to two lines, smaller when it does not fit, cut short with an ellipsis as a last resort.</summary>
    private static void DrawLabel(SKCanvas canvas, string text, SKRect box, float size, SKPaint ink)
    {
        using var font = new SKFont(SKTypeface.FromFamilyName(null, SKFontStyle.Normal), size);
        string[] lines;
        while (true)
        {
            lines = Wrap(text, font, box.Width);
            if (lines.Length <= 2 || font.Size <= 9)
            {
                break;
            }

            font.Size -= 1;
        }

        if (lines.Length > 2)
        {
            lines = [lines[0], Fit(string.Join(' ', lines.Skip(1)), font, box.Width)];
        }

        font.GetFontMetrics(out var metrics);
        var lineHeight = metrics.Descent - metrics.Ascent;
        var y = box.Bottom - lineHeight * lines.Length - metrics.Ascent;
        foreach (var line in lines)
        {
            canvas.DrawText(Fit(line, font, box.Width), box.MidX, y, SKTextAlign.Center, font, ink);
            y += lineHeight;
        }
    }

    private static string[] Wrap(string text, SKFont font, float width)
    {
        var lines = new List<string>();
        var line = string.Empty;
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = line.Length == 0 ? word : line + " " + word;
            if (line.Length > 0 && font.MeasureText(candidate) > width)
            {
                lines.Add(line);
                line = word;
            }
            else
            {
                line = candidate;
            }
        }

        if (line.Length > 0)
        {
            lines.Add(line);
        }

        return [.. lines];
    }

    private static string Fit(string text, SKFont font, float width)
    {
        if (font.MeasureText(text) <= width)
        {
            return text;
        }

        while (text.Length > 1 && font.MeasureText(text + "…") > width)
        {
            text = text[..^1];
        }

        return text + "…";
    }
}
