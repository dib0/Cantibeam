namespace Cantibeam.Core.Themes;

public enum BackgroundKind
{
    Color,
    Image,
    Video,

    /// <summary>A live picture from a camera or capture card; <see cref="Theme.BackgroundPath"/> names the device, empty for the default one.</summary>
    Camera,
}

/// <summary>Horizontal text alignment. Values match Quelea's theme integers.</summary>
public enum TextAlign
{
    Left = -1,
    Center = 0,
    Right = 1,
}

/// <summary>Text block position on screen. Values match Quelea's 3x3 grid index.</summary>
public enum TextPosition
{
    Default = -1,
    TopLeft = 0,
    TopCenter = 1,
    TopRight = 2,
    MiddleLeft = 3,
    Middle = 4,
    MiddleRight = 5,
    BottomLeft = 6,
    BottomCenter = 7,
    BottomRight = 8,
}

public sealed record TextShadow
{
    public bool Enabled { get; init; } = true;
    public ThemeColor Color { get; init; } = new(0, 0, 0, 200);
    public double OffsetX { get; init; } = 3;
    public double OffsetY { get; init; } = 3;
    public double Radius { get; init; } = 2;
}

/// <summary>Visual style of projected text: fonts, colours, background and layout.</summary>
public sealed record Theme
{
    public string Name { get; init; } = "Default";
    public string FontFamily { get; init; } = "Noto Sans";
    public ThemeColor FontColor { get; init; } = ThemeColor.White;
    public bool Bold { get; init; }
    public bool Italic { get; init; }
    public string TranslateFontFamily { get; init; } = "Noto Sans";
    public ThemeColor TranslateFontColor { get; init; } = new(255, 255, 128);
    public bool TranslateBold { get; init; }
    public bool TranslateItalic { get; init; } = true;
    public BackgroundKind BackgroundKind { get; init; } = BackgroundKind.Color;
    public ThemeColor BackgroundColor { get; init; } = ThemeColor.Black;

    /// <summary>Path to the image or video background, for Image and Video kinds.</summary>
    public string? BackgroundPath { get; init; }

    /// <summary>What the background player plays for this theme: the video file or the camera, or null for none.</summary>
    public string? BackgroundSource => BackgroundKind switch
    {
        BackgroundKind.Video => BackgroundPath,
        BackgroundKind.Camera => CaptureDevice.Source(BackgroundPath),
        _ => null,
    };

    public bool StretchVideo { get; init; } = true;
    public TextShadow Shadow { get; init; } = new();
    public TextPosition Position { get; init; } = TextPosition.Default;
    public TextAlign Alignment { get; init; } = TextAlign.Center;

    /// <summary>Show lyrics and translations in capitals; the stored text is unchanged (Quelea PR #246).</summary>
    public bool Uppercase { get; init; }

    /// <summary>Extra space kept free around the text, in percent of the screen size (Quelea #145, PR #190).</summary>
    public double MarginPercent { get; init; }

    /// <summary>
    /// How long slides of items with this theme fade into each other, in milliseconds (0 cuts); null uses the fade
    /// time in Options.
    /// </summary>
    public int? FadeMilliseconds { get; init; }

    /// <summary>The longest fade a theme can have.</summary>
    public const int MaxFadeMilliseconds = 5000;

    public static Theme Default { get; } = new() { Name = "White on Black" };
}
