using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Cantibeam.App.Services;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Themes;

namespace Cantibeam.App.Controls;

/// <summary>
/// Renders a slide with its theme directly to the drawing context. Used for the projector,
/// the stage view and the preview/live thumbnails, so what you preview is what is projected.
/// </summary>
public sealed class SlideView : Control
{
    public static readonly StyledProperty<Slide?> SlideProperty = AvaloniaProperty.Register<SlideView, Slide?>(nameof(Slide));
    public static readonly StyledProperty<Theme?> SlideThemeProperty = AvaloniaProperty.Register<SlideView, Theme?>(nameof(SlideTheme));
    public static readonly StyledProperty<bool> IsBlackProperty = AvaloniaProperty.Register<SlideView, bool>(nameof(IsBlack));
    public static readonly StyledProperty<bool> HideTextProperty = AvaloniaProperty.Register<SlideView, bool>(nameof(HideText));

    /// <summary>Leave out the theme's background picture or video: the text shows on black.</summary>
    public static readonly StyledProperty<bool> HideBackgroundProperty = AvaloniaProperty.Register<SlideView, bool>(nameof(HideBackground));

    /// <summary>Leave the background out altogether, so the text can be laid over another picture (NDI with transparency).</summary>
    public static readonly StyledProperty<bool> IsTransparentProperty = AvaloniaProperty.Register<SlideView, bool>(nameof(IsTransparent));
    public static readonly StyledProperty<int> FadeMillisecondsProperty = AvaloniaProperty.Register<SlideView, int>(nameof(FadeMilliseconds));
    public static readonly StyledProperty<double> MinFontSizeProperty = AvaloniaProperty.Register<SlideView, double>(nameof(MinFontSize), 24);
    public static readonly StyledProperty<double> MaxFontSizeProperty = AvaloniaProperty.Register<SlideView, double>(nameof(MaxFontSize), 96);

    /// <summary>Stage mode: plain large text on black with the next slide's first line, for musicians.</summary>
    public static readonly StyledProperty<bool> StageModeProperty = AvaloniaProperty.Register<SlideView, bool>(nameof(StageMode));
    public static readonly StyledProperty<Slide?> NextSlideProperty = AvaloniaProperty.Register<SlideView, Slide?>(nameof(NextSlide));

    /// <summary>Stage mode only: show each lyric line's chords above it, in a monospaced font so they line up.</summary>
    public static readonly StyledProperty<bool> ShowChordsProperty = AvaloniaProperty.Register<SlideView, bool>(nameof(ShowChords));

    /// <summary>Semitones to move the chords on the stage view by; 0 shows them as written.</summary>
    public static readonly StyledProperty<int> ChordTransposeProperty = AvaloniaProperty.Register<SlideView, int>(nameof(ChordTranspose));

    /// <summary>Stage mode only: show the whole next slide below the live one, instead of its first line.</summary>
    public static readonly StyledProperty<bool> WholeNextSlideProperty = AvaloniaProperty.Register<SlideView, bool>(nameof(WholeNextSlide));

    /// <summary>Stage mode only: how much larger the text is, from 1 to 2.</summary>
    public static readonly StyledProperty<double> StageTextScaleProperty = AvaloniaProperty.Register<SlideView, double>(nameof(StageTextScale), 1);

    /// <summary>When the live item went live; countdowns count from here. Null shows a countdown's full duration.</summary>
    public static readonly StyledProperty<DateTime?> TimerStartProperty = AvaloniaProperty.Register<SlideView, DateTime?>(nameof(TimerStart));

    /// <summary>Gives the times for {clock}, {item}, {service} and {stopwatch} in the slide text; without it they show 0:00 and the clock.</summary>
    public static readonly StyledProperty<SlideFields.ISource?> FieldSourceProperty = AvaloniaProperty.Register<SlideView, SlideFields.ISource?>(nameof(FieldSource));

    /// <summary>The live player; when its file is this slide's video, its frames are drawn.</summary>
    public static readonly StyledProperty<MediaPlayback?> PlaybackProperty = AvaloniaProperty.Register<SlideView, MediaPlayback?>(nameof(Playback));

    /// <summary>The theme background player; when its file is the theme's background video, its frames are the background.</summary>
    public static readonly StyledProperty<MediaPlayback?> BackgroundPlaybackProperty = AvaloniaProperty.Register<SlideView, MediaPlayback?>(nameof(BackgroundPlayback));

    /// <summary>Show "video"/"audio" captions where there is no picture; off on the projector.</summary>
    public static readonly StyledProperty<bool> ShowMediaLabelsProperty = AvaloniaProperty.Register<SlideView, bool>(nameof(ShowMediaLabels), true);

    /// <summary>Show the logo on black instead of the slide (not in stage mode).</summary>
    public static readonly StyledProperty<bool> ShowLogoProperty = AvaloniaProperty.Register<SlideView, bool>(nameof(ShowLogo));
    public static readonly StyledProperty<string?> LogoPathProperty = AvaloniaProperty.Register<SlideView, string?>(nameof(LogoPath));
    public static readonly StyledProperty<double> LogoSizePercentProperty = AvaloniaProperty.Register<SlideView, double>(nameof(LogoSizePercent), 50);

    private const string MonospaceFonts = "Cascadia Mono, Consolas, DejaVu Sans Mono, Liberation Mono, Noto Sans Mono, Courier New";

    private const double DesignHeight = 1080;
    private Frame? _previous;
    private DateTime _fadeStart;
    private LayoutCache? _layoutCache;
    private LayoutCache? _previousLayoutCache;
    private DispatcherTimer? _countdownTimer;
    private string? _countdownText;

    static SlideView()
    {
        AffectsRender<SlideView>(SlideProperty, SlideThemeProperty, IsBlackProperty, HideTextProperty, HideBackgroundProperty, IsTransparentProperty, ShowLogoProperty, LogoPathProperty, LogoSizePercentProperty, StageModeProperty, NextSlideProperty, ShowChordsProperty, ChordTransposeProperty, WholeNextSlideProperty, StageTextScaleProperty, MinFontSizeProperty, MaxFontSizeProperty);
        ClipToBoundsProperty.OverrideDefaultValue<SlideView>(true);
    }

    public SlideView()
    {
        ImageCache.ImageLoaded += OnImageLoaded;
    }

    public Slide? Slide { get => GetValue(SlideProperty); set => SetValue(SlideProperty, value); }
    public Theme? SlideTheme { get => GetValue(SlideThemeProperty); set => SetValue(SlideThemeProperty, value); }
    public bool IsBlack { get => GetValue(IsBlackProperty); set => SetValue(IsBlackProperty, value); }
    public bool HideText { get => GetValue(HideTextProperty); set => SetValue(HideTextProperty, value); }
    public bool HideBackground { get => GetValue(HideBackgroundProperty); set => SetValue(HideBackgroundProperty, value); }
    public bool IsTransparent { get => GetValue(IsTransparentProperty); set => SetValue(IsTransparentProperty, value); }
    public int FadeMilliseconds { get => GetValue(FadeMillisecondsProperty); set => SetValue(FadeMillisecondsProperty, value); }

    /// <summary>The fade in use: the live theme's own transition, or the one from Options. The stage view never fades.</summary>
    public int EffectiveFade => StageMode ? 0 : SlideTheme?.FadeMilliseconds ?? FadeMilliseconds;
    public double MinFontSize { get => GetValue(MinFontSizeProperty); set => SetValue(MinFontSizeProperty, value); }
    public double MaxFontSize { get => GetValue(MaxFontSizeProperty); set => SetValue(MaxFontSizeProperty, value); }
    public bool StageMode { get => GetValue(StageModeProperty); set => SetValue(StageModeProperty, value); }
    public Slide? NextSlide { get => GetValue(NextSlideProperty); set => SetValue(NextSlideProperty, value); }
    public bool ShowChords { get => GetValue(ShowChordsProperty); set => SetValue(ShowChordsProperty, value); }

    public int ChordTranspose { get => GetValue(ChordTransposeProperty); set => SetValue(ChordTransposeProperty, value); }
    public bool WholeNextSlide { get => GetValue(WholeNextSlideProperty); set => SetValue(WholeNextSlideProperty, value); }
    public double StageTextScale { get => GetValue(StageTextScaleProperty); set => SetValue(StageTextScaleProperty, value); }
    public DateTime? TimerStart { get => GetValue(TimerStartProperty); set => SetValue(TimerStartProperty, value); }

    public SlideFields.ISource? FieldSource { get => GetValue(FieldSourceProperty); set => SetValue(FieldSourceProperty, value); }
    public MediaPlayback? Playback { get => GetValue(PlaybackProperty); set => SetValue(PlaybackProperty, value); }
    public MediaPlayback? BackgroundPlayback { get => GetValue(BackgroundPlaybackProperty); set => SetValue(BackgroundPlaybackProperty, value); }
    public bool ShowMediaLabels { get => GetValue(ShowMediaLabelsProperty); set => SetValue(ShowMediaLabelsProperty, value); }
    public bool ShowLogo { get => GetValue(ShowLogoProperty); set => SetValue(ShowLogoProperty, value); }
    public string? LogoPath { get => GetValue(LogoPathProperty); set => SetValue(LogoPathProperty, value); }
    public double LogoSizePercent { get => GetValue(LogoSizePercentProperty); set => SetValue(LogoSizePercentProperty, value); }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ImageCache.ImageLoaded -= OnImageLoaded;
        _countdownTimer?.Stop();
        _countdownTimer = null;
        if (Playback is { } playback)
        {
            playback.FrameReady -= OnFrameReady;
        }

        if (BackgroundPlayback is { } background)
        {
            background.FrameReady -= OnBackgroundFrameReady;
        }

        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ImageCache.ImageLoaded -= OnImageLoaded;
        ImageCache.ImageLoaded += OnImageLoaded;
        base.OnAttachedToVisualTree(e);
        UpdateCountdownTimer();
        if (Playback is { } playback)
        {
            playback.FrameReady -= OnFrameReady;
            playback.FrameReady += OnFrameReady;
        }

        if (BackgroundPlayback is { } background)
        {
            background.FrameReady -= OnBackgroundFrameReady;
            background.FrameReady += OnBackgroundFrameReady;
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SlideProperty || change.Property == SlideThemeProperty || change.Property == IsBlackProperty || change.Property == HideTextProperty || change.Property == ShowLogoProperty)
        {
            if (EffectiveFade > 0 && IsEffectivelyVisible && Bounds.Width > 0)
            {
                _previous = new Frame(
                    change.Property == SlideProperty ? (Slide?)change.OldValue : Slide,
                    change.Property == SlideThemeProperty ? (Theme?)change.OldValue : SlideTheme,
                    change.Property == IsBlackProperty ? (bool)change.OldValue! : IsBlack,
                    change.Property == HideTextProperty ? (bool)change.OldValue! : HideText,
                    change.Property == ShowLogoProperty ? (bool)change.OldValue! : ShowLogo);
                _previousLayoutCache = _layoutCache;
                _fadeStart = DateTime.UtcNow;
            }

            _layoutCache = null;
            UpdateCountdownTimer();
        }
        else if (change.Property == PlaybackProperty)
        {
            if (change.OldValue is MediaPlayback old)
            {
                old.FrameReady -= OnFrameReady;
            }

            if (change.NewValue is MediaPlayback playback && VisualRoot is not null)
            {
                playback.FrameReady += OnFrameReady;
            }
        }
        else if (change.Property == BackgroundPlaybackProperty)
        {
            if (change.OldValue is MediaPlayback old)
            {
                old.FrameReady -= OnBackgroundFrameReady;
            }

            if (change.NewValue is MediaPlayback background && VisualRoot is not null)
            {
                background.FrameReady += OnBackgroundFrameReady;
            }
        }
        else if (change.Property == TimerStartProperty || change.Property == FieldSourceProperty)
        {
            _layoutCache = null;
            InvalidateVisual();
        }
        else if (change.Property == MinFontSizeProperty || change.Property == MaxFontSizeProperty || change.Property == StageModeProperty || change.Property == ShowChordsProperty || change.Property == ChordTransposeProperty || change.Property == NextSlideProperty
            || change.Property == WholeNextSlideProperty || change.Property == StageTextScaleProperty)
        {
            _layoutCache = null;
        }
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        if (bounds.Width < 1 || bounds.Height < 1)
        {
            return;
        }

        // The pictures drawn this time are kept, so a picture the cache dropped is still shown while it is
        // decoded again, instead of a blank screen.
        _drawn = new Dictionary<string, Bitmap>(StringComparer.Ordinal);
        try
        {
            RenderFrames(context, bounds);
        }
        finally
        {
            _shown = _drawn;
        }
    }

    private Dictionary<string, Bitmap> _shown = new(StringComparer.Ordinal);
    private Dictionary<string, Bitmap> _drawn = new(StringComparer.Ordinal);

    /// <summary>The picture at <paramref name="path"/>: from the cache, or the one drawn last time while it reloads.</summary>
    private Bitmap? Picture(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        var bitmap = ImageCache.TryGet(path) ?? _shown.GetValueOrDefault(path);
        if (bitmap is not null)
        {
            _drawn[path] = bitmap;
        }

        return bitmap;
    }

    private void RenderFrames(DrawingContext context, Rect bounds)
    {
        var current = new Frame(Slide, SlideTheme, IsBlack, HideText, ShowLogo);
        var progress = 1.0;
        if (_previous is not null)
        {
            progress = Math.Clamp((DateTime.UtcNow - _fadeStart).TotalMilliseconds / Math.Max(1, EffectiveFade), 0, 1);
            if (progress >= 1)
            {
                _previous = null;
                _previousLayoutCache = null;
            }
        }

        if (!IsTransparent)
        {
            context.FillRectangle(Brushes.Black, bounds);
        }

        if (_previous is { } previous)
        {
            // Without a background the new text does not cover the old: the old fades out as the new fades in.
            using (context.PushOpacity(IsTransparent ? 1 - progress : 1))
            {
                DrawFrame(context, bounds, previous, ref _previousLayoutCache);
            }

            using (context.PushOpacity(progress))
            {
                DrawFrame(context, bounds, current, ref _layoutCache);
            }

            TopLevel.GetTopLevel(this)?.RequestAnimationFrame(_ => InvalidateVisual());
        }
        else
        {
            DrawFrame(context, bounds, current, ref _layoutCache);
        }
    }

    private void DrawFrame(DrawingContext context, Rect bounds, Frame frame, ref LayoutCache? cache)
    {
        if (frame.IsBlack)
        {
            if (IsTransparent)
            {
                return; // Nothing over the camera picture.
            }

            context.FillRectangle(Brushes.Black, bounds);
            return;
        }

        if (frame.ShowLogo && !StageMode)
        {
            if (!IsTransparent)
            {
                context.FillRectangle(Brushes.Black, bounds);
            }

            if (Picture(LogoPath) is { } logo)
            {
                var size = Math.Clamp(LogoSizePercent, 5, 100) / 100;
                var box = new Rect(0, 0, bounds.Width * size, bounds.Height * size);
                context.DrawImage(logo, Fit(logo.Size, box.WithX((bounds.Width - box.Width) / 2).WithY((bounds.Height - box.Height) / 2), cover: false));
            }

            return;
        }

        var theme = frame.Theme ?? Core.Themes.Theme.Default;
        var scale = bounds.Height / DesignHeight;

        // Laid out for another size (the projector was unplugged and back, a stage message took room): again.
        if (cache is not null && cache.Size != bounds.Size)
        {
            cache = null;
        }

        if (StageMode)
        {
            context.FillRectangle(Brushes.Black, bounds);
            if (frame.Slide is { } s && !frame.HideText)
            {
                var (stageSlide, stageFit) = WithCountdownText(s);
                s = stageSlide;
                cache ??= Layout(bounds, s, stageFit, Core.Themes.Theme.Default with { FontFamily = "Inter", Alignment = TextAlign.Left, Position = TextPosition.TopLeft, Shadow = new TextShadow { Enabled = false } }, scale, stage: true) with { Size = bounds.Size };
                DrawText(context, cache, Core.Themes.Theme.Default with { Shadow = new TextShadow { Enabled = false } }, scale);
            }

            return;
        }

        DrawBackground(context, bounds, theme);
        if (frame.Slide is not { } slide)
        {
            return;
        }

        if (slide.Design is { } design)
        {
            if (!frame.HideText)
            {
                DrawDesign(context, bounds, design, theme, scale);
            }

            return;
        }

        if (slide.ImagePath is { } image)
        {
            context.FillRectangle(Brushes.Black, bounds);
            if (Picture(image) is { } bitmap)
            {
                context.DrawImage(bitmap, Fit(bitmap.Size, bounds, cover: false));
            }

            return;
        }

        if (slide.VideoPath is { } video)
        {
            context.FillRectangle(Brushes.Black, bounds);
            if (Playback is { } playback && string.Equals(playback.CurrentPath, video, StringComparison.Ordinal) && playback.Frame is { } videoFrame)
            {
                context.DrawImage(videoFrame, Fit(videoFrame.Size, bounds, cover: false));
            }
            else if (ShowMediaLabels)
            {
                DrawCaption(context, bounds, scale, "▶  " + Path.GetFileName(video));
            }

            return;
        }

        if (slide.WebAddress is { } page)
        {
            // On the projector a browser lies over this; see WebPageView.
            context.FillRectangle(Brushes.Black, bounds);
            if (ShowMediaLabels)
            {
                DrawCaption(context, bounds, scale, "◎  " + page);
            }

            return;
        }

        if (slide.AudioPath is { } audio)
        {
            // The projector keeps the theme background while music plays.
            if (ShowMediaLabels)
            {
                DrawCaption(context, bounds, scale, "♪  " + Path.GetFileName(audio));
            }

            return;
        }

        if (frame.HideText)
        {
            return;
        }

        var (shown, fit) = WithCountdownText(slide);
        cache ??= Layout(bounds, shown, fit, theme, scale, stage: false) with { Size = bounds.Size };
        DrawText(context, cache, theme, scale);
    }

    private static void DrawCaption(DrawingContext context, Rect bounds, double scale, string text)
    {
        var label = Text(text, "Inter", 64 * scale, FontWeight.Normal, FontStyle.Normal, Brushes.Gray, bounds.Width * 0.9, TextAlignment.Center);
        context.DrawText(label, new Point(bounds.Width * 0.05, (bounds.Height - label.Height) / 2));
    }

    // The texts of own slides at the size that fits their box: a fade draws them many times.
    private readonly Dictionary<(DesignElement Element, string Text, string Font, double Scale, bool Shadow), FormattedText> _designTexts = [];

    private void DrawDesign(DrawingContext context, Rect bounds, DesignPage page, Theme theme, double scale)
    {
        if (page.Background is { } background && !HideBackground && !IsTransparent)
        {
            context.FillRectangle(new SolidColorBrush(ToColor(background)), bounds);
        }

        foreach (var e in page.Elements)
        {
            var box = new Rect(e.X / 100 * bounds.Width, e.Y / 100 * bounds.Height, e.Width / 100 * bounds.Width, e.Height / 100 * bounds.Height);
            var fill = e.Fill.A > 0 ? new SolidColorBrush(ToColor(e.Fill)) : null;
            var pen = e.LineWidth > 0 ? new Pen(new SolidColorBrush(ToColor(e.Color)), e.LineWidth * scale) : null;
            switch (e.Kind)
            {
                case DesignKind.Rectangle:
                    context.DrawRectangle(fill, pen, box);
                    break;
                case DesignKind.Ellipse:
                    context.DrawEllipse(fill, pen, box);
                    break;
                case DesignKind.Line when pen is not null:
                    // A flat box is a straight line, not one that slopes a little.
                    context.DrawLine(pen,
                        e.Width <= DesignElement.MinSize ? new Point(box.Center.X, box.Top) : e.Height <= DesignElement.MinSize ? new Point(box.Left, box.Center.Y) : box.TopLeft,
                        e.Width <= DesignElement.MinSize ? new Point(box.Center.X, box.Bottom) : e.Height <= DesignElement.MinSize ? new Point(box.Right, box.Center.Y) : box.BottomRight);
                    break;
                case DesignKind.Picture when Picture(e.Path) is { } bitmap:
                    var place = Fit(bitmap.Size, box, cover: false);
                    context.DrawImage(bitmap, place);
                    if (pen is not null)
                    {
                        context.DrawRectangle(pen, place);
                    }

                    break;
                case DesignKind.Text:
                    if (fill is not null)
                    {
                        context.FillRectangle(fill, box);
                    }

                    var shown = Core.Lyrics.InlineFormat.Strip(SlideFields.Expand(e.Text, FieldValue));
                    if (string.IsNullOrWhiteSpace(shown))
                    {
                        break;
                    }

                    var text = DesignText(e, shown, theme, box, scale, shadow: false);
                    var origin = new Point(box.Left, box.Center.Y - text.Height / 2);
                    if (theme.Shadow.Enabled && fill is null)
                    {
                        context.DrawText(DesignText(e, shown, theme, box, scale, shadow: true), origin + new Vector(theme.Shadow.OffsetX * scale, theme.Shadow.OffsetY * scale));
                    }

                    context.DrawText(text, origin);
                    break;
            }
        }
    }

    private FormattedText DesignText(DesignElement e, string shown, Theme theme, Rect box, double scale, bool shadow)
    {
        var font = e.FontFamily.Length > 0 ? e.FontFamily : theme.FontFamily;
        var key = (e, shown, font, scale, shadow);
        if (_designTexts.TryGetValue(key, out var known))
        {
            return known;
        }

        var brush = new SolidColorBrush(ToColor(shadow ? theme.Shadow.Color : e.Color));
        var align = e.Align switch { TextAlign.Left => TextAlignment.Left, TextAlign.Right => TextAlignment.Right, _ => TextAlignment.Center };
        FormattedText At(double size) => Text(shown, font, size, e.Bold ? FontWeight.Bold : FontWeight.Normal, e.Italic ? FontStyle.Italic : FontStyle.Normal, brush, box.Width, align);
        var size = e.FontSize * scale;
        var text = At(size);
        while (text.Height > box.Height && size > 8 * scale)
        {
            size *= 0.94;
            text = At(size);
        }

        if (_designTexts.Count > 200)
        {
            _designTexts.Clear();
        }

        return _designTexts[key] = text;
    }

    private void OnFrameReady(object? sender, EventArgs e)
    {
        if (Slide?.VideoPath is not null || _previous?.Slide?.VideoPath is not null)
        {
            InvalidateVisual();
        }
    }

    private void DrawBackground(DrawingContext context, Rect bounds, Theme theme)
    {
        if (IsTransparent)
        {
            return;
        }

        if (HideBackground)
        {
            context.FillRectangle(Brushes.Black, bounds);
            return;
        }

        context.FillRectangle(new SolidColorBrush(ToColor(theme.BackgroundColor)), bounds);
        if (theme.BackgroundKind == BackgroundKind.Image && Picture(theme.BackgroundPath) is { } bitmap)
        {
            context.DrawImage(bitmap, Fit(bitmap.Size, bounds, cover: true));
        }
        else if (theme.BackgroundSource is { } source && BackgroundPlayback is { } player
            && string.Equals(player.CurrentPath, source, StringComparison.Ordinal) && player.Frame is { } frame)
        {
            // A stretched video fills the screen (cropping the edges); otherwise it is fitted inside it.
            context.DrawImage(frame, Fit(frame.Size, bounds, cover: theme.StretchVideo));
        }
    }

    private void OnBackgroundFrameReady(object? sender, EventArgs e)
    {
        if (SlideTheme?.BackgroundSource is not null || _previous?.Theme?.BackgroundSource is not null)
        {
            InvalidateVisual();
        }
    }

    private void DrawText(DrawingContext context, LayoutCache layout, Theme theme, double scale)
    {
        if (theme.Shadow.Enabled && layout.Shadow is not null)
        {
            var offset = new Vector(theme.Shadow.OffsetX * scale, theme.Shadow.OffsetY * scale);
            foreach (var (text, origin) in layout.Shadow)
            {
                context.DrawText(text, origin + offset);
            }
        }

        foreach (var (text, origin) in layout.Items)
        {
            context.DrawText(text, origin);
        }

        if (layout.Qr is { } qr)
        {
            context.FillRectangle(Brushes.White, qr.Box);
            context.DrawImage(qr.Image, qr.Box);
        }
    }

    /// <summary>
    /// For a countdown, the slide with the current remaining time, and the lines to size the font by:
    /// every digit as 0, so the text keeps its size while the digits change.
    /// </summary>
    private (Slide Slide, IReadOnlyList<string>? FitLines) WithCountdownText(Slide slide)
    {
        if (slide.Countdown is not { } spec)
        {
            if (!SlideFields.HasFields(slide))
            {
                return (slide, null);
            }

            var expanded = SlideFields.Expand(slide, FieldValue);
            _countdownText = TickText(slide);
            return (expanded, [.. expanded.Lines.Select(ZeroDigits)]);
        }

        var lines = spec.Lines(spec.Remaining(TimerStart, DateTime.Now));
        _countdownText = string.Join('|', lines);
        return (slide with { Lines = lines }, [.. lines.Select(ZeroDigits)]);
    }

    // Every digit as 0, so text with a running time keeps its size while the digits change.
    private static string ZeroDigits(string line) => new([.. line.Select(c => char.IsAsciiDigit(c) ? '0' : c)]);

    /// <summary>The value of a placeholder in the slide text, from <see cref="FieldSource"/> or this view's own clock.</summary>
    public string? FieldValue(string field) => FieldSource?.FieldValue(field) ?? field switch
    {
        SlideFields.Clock => DateTime.Now.ToString("HH:mm", System.Globalization.CultureInfo.CurrentCulture),
        SlideFields.Item => ViewModels.StageDisplay.Duration(TimerStart is { } start ? DateTime.Now - start : TimeSpan.Zero),
        SlideFields.Service or SlideFields.Stopwatch => "0:00",
        _ => null,
    };

    // What the running text shows now; the view lays out again only when it changes.
    private string TickText(Slide slide) => slide.Countdown is { } spec
        ? string.Join('|', spec.Lines(spec.Remaining(TimerStart, DateTime.Now)))
        : string.Join('|', SlideFields.All.Where(f => slide.Lines.Concat(slide.TranslationLines).Concat(slide.FooterLines).Any(l => l.Contains(f, StringComparison.OrdinalIgnoreCase))).Select(FieldValue));

    private void UpdateCountdownTimer()
    {
        var needed = (Slide?.Countdown is not null || SlideFields.HasFields(Slide)) && VisualRoot is not null;
        if (needed && _countdownTimer is null)
        {
            _countdownTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Render, (_, _) => OnCountdownTick());
            _countdownTimer.Start();
        }
        else if (!needed && _countdownTimer is not null)
        {
            _countdownTimer.Stop();
            _countdownTimer = null;
        }
    }

    private void OnCountdownTick()
    {
        if (Slide is not { } slide || (slide.Countdown is null && !SlideFields.HasFields(slide)))
        {
            return;
        }

        // Only lay out again when the shown text changes, about once a second.
        if (TickText(slide) != _countdownText)
        {
            _layoutCache = null;
            InvalidateVisual();
        }
    }

    // The font size range of the slide being laid out: its own (Bible text) or the general one.
    private double _minSize;
    private double _maxSize;

    private LayoutCache Layout(Rect bounds, Slide slide, IReadOnlyList<string>? fitLines, Theme theme, double scale, bool stage)
    {
        _minSize = slide.MinFontSize ?? MinFontSize;
        _maxSize = Math.Max(_minSize, slide.MaxFontSize ?? MaxFontSize);
        // The theme margin is extra space on top of the standard 5% border.
        var margin = bounds.Width * (0.05 + Math.Clamp(theme.MarginPercent, 0, 30) / 100);
        var footerText = !stage && slide.FooterLines.Count > 0 ? string.Join(Environment.NewLine, slide.FooterLines.Where(l => !string.IsNullOrWhiteSpace(l))) : string.Empty;
        FormattedText? footer = null;
        var footerHeight = 0.0;
        if (footerText.Length > 0)
        {
            footer = Text(footerText, theme.FontFamily, 28 * scale, FontWeight.Normal, FontStyle.Normal, new SolidColorBrush(ToColor(theme.FontColor)), bounds.Width - 2 * margin);
            footerHeight = footer.Height + margin * 0.4;
        }

        var area = new Rect(margin, margin * 0.8, bounds.Width - 2 * margin, bounds.Height - 1.6 * margin - footerHeight);

        // An announcement's QR code takes the bottom right corner; the text keeps to its left.
        (Bitmap Image, Rect Box)? qr = null;
        if (!stage && slide.QrLink is { Length: > 0 } link)
        {
            var side = Math.Min(area.Height * 0.42, area.Width * 0.28);
            qr = (QrImage(link), new Rect(area.Right - side, area.Bottom - side, side, side));
            area = area.WithWidth(Math.Max(1, area.Width - side - margin * 0.5));
        }

        // An announcement's title line: bold, at most a third of the height, above the text.
        FormattedText? heading = null;
        FormattedText? headingShadow = null;
        var headingTop = area.Top;
        if (!stage && !string.IsNullOrWhiteSpace(slide.Heading))
        {
            var headingText = theme.Uppercase ? slide.Heading.ToUpper(CultureInfo.CurrentCulture) : slide.Heading;
            var headingAlign = theme.Alignment switch { TextAlign.Left => TextAlignment.Left, TextAlign.Right => TextAlignment.Right, _ => TextAlignment.Center };
            var headingSize = Math.Min(MaxFontSize, 90) * scale;
            heading = Text(headingText, theme.FontFamily, headingSize, FontWeight.Bold, FontStyle.Normal, new SolidColorBrush(ToColor(theme.FontColor)), area.Width, headingAlign);
            while ((heading.Height > area.Height * 0.33 || heading.WidthIncludingTrailingWhitespace > area.Width) && headingSize > 12 * scale)
            {
                headingSize *= 0.9;
                heading = Text(headingText, theme.FontFamily, headingSize, FontWeight.Bold, FontStyle.Normal, new SolidColorBrush(ToColor(theme.FontColor)), area.Width, headingAlign);
            }

            if (theme.Shadow.Enabled)
            {
                headingShadow = Text(headingText, theme.FontFamily, headingSize, FontWeight.Bold, FontStyle.Normal, new SolidColorBrush(ToColor(theme.Shadow.Color)), area.Width, headingAlign);
            }

            var used = heading.Height + 16 * scale;
            area = new Rect(area.X, area.Y + used, area.Width, Math.Max(1, area.Height - used));
        }

        // Stage view names the section (Verse 1, Chorus) so musicians know where they are (Quelea #524).
        FormattedText? sectionLabel = null;
        var textScale = stage ? Math.Clamp(StageTextScale, 1, 2) : 1;
        if (stage && !string.IsNullOrWhiteSpace(slide.Label) && !slide.IsProse)
        {
            sectionLabel = Text(slide.Label, "Inter", 36 * scale * textScale, FontWeight.SemiBold, FontStyle.Normal, Brushes.LightSkyBlue, area.Width);
            var labelSpace = sectionLabel.Height + 12 * scale;
            area = new Rect(area.X, area.Y + labelSpace, area.Width, area.Height - labelSpace);
        }
        var nextText = stage && NextSlide is { Lines.Count: > 0 } n
            ? "→ " + Core.Lyrics.InlineFormat.Strip(WholeNextSlide ? string.Join(Environment.NewLine, n.Lines) : n.Lines[0])
            : null;
        FormattedText? next = null;
        if (nextText is not null)
        {
            // The whole next slide may take at most 40% of the height; its text shrinks to fit.
            var nextSize = 40 * scale * textScale;
            next = Text(nextText, "Inter", nextSize, FontWeight.Normal, FontStyle.Italic, Brushes.Gold, area.Width);
            while (WholeNextSlide && next.Height > area.Height * 0.4 && nextSize > 12 * scale)
            {
                nextSize *= 0.9;
                next = Text(nextText, "Inter", nextSize, FontWeight.Normal, FontStyle.Italic, Brushes.Gold, area.Width);
            }

            area = area.WithHeight(area.Height - next.Height - 20 * scale);
        }

        var mainText = string.Join(Environment.NewLine, slide.Lines);
        var mainFont = theme.FontFamily;
        List<(int Start, int Length)>? chordRanges = null;
        if (stage && ShowChords && slide.ChordLines.Count == slide.Lines.Count)
        {
            // Chord lines go above their lyric line; a monospaced font keeps each chord over its syllable.
            var builder = new System.Text.StringBuilder();
            chordRanges = [];
            for (var i = 0; i < slide.Lines.Count; i++)
            {
                if (builder.Length > 0)
                {
                    builder.Append(Environment.NewLine);
                }

                if (slide.ChordLines[i].Length > 0)
                {
                    var chords = ChordTranspose == 0 ? slide.ChordLines[i] : Core.Lyrics.ChordTransposer.TransposeLine(slide.ChordLines[i], ChordTranspose);
                    chordRanges.Add((builder.Length, chords.Length));
                    builder.Append(chords).Append(Environment.NewLine);
                }

                builder.Append(slide.Lines[i]);
            }

            mainText = builder.ToString();
            mainFont = MonospaceFonts;
        }

        var translation = slide.TranslationLines.Count > 0 ? string.Join(Environment.NewLine, slide.TranslationLines) : null;
        if (translation is not null && (chordRanges is not null || slide.IsProse))
        {
            // Shown on its own; an interleaved translation has its tags read with the lyrics.
            translation = Core.Lyrics.InlineFormat.Strip(translation);
        }
        if (theme.Uppercase && !stage)
        {
            mainText = mainText.ToUpper(CultureInfo.CurrentCulture);
            translation = translation?.ToUpper(CultureInfo.CurrentCulture);
        }
        var align = theme.Alignment switch { TextAlign.Left => TextAlignment.Left, TextAlign.Right => TextAlignment.Right, _ => TextAlignment.Center };
        var weight = theme.Bold ? FontWeight.Bold : FontWeight.Normal;
        var style = theme.Italic ? FontStyle.Italic : FontStyle.Normal;
        var brush = new SolidColorBrush(stage ? Colors.White : ToColor(theme.FontColor));
        var tBrush = new SolidColorBrush(ToColor(theme.TranslateFontColor));
        var shadowBrush = new SolidColorBrush(ToColor(theme.Shadow.Color));

        // Binary search the largest size at which every line fits unwrapped (lyric lines stay whole,
        // as in Quelea). Only when even the minimum size is too wide do lines wrap.
        var transWeight = theme.TranslateBold ? FontWeight.Bold : FontWeight.Normal;
        var transStyle = theme.TranslateItalic ? FontStyle.Italic : FontStyle.Normal;
        if (slide.SideBySide && translation is not null && !stage)
        {
            return LayoutColumns(bounds, area, margin, footer, [Core.Lyrics.InlineFormat.Strip(mainText), Core.Lyrics.InlineFormat.Strip(translation), .. slide.MoreColumns.Select(t => theme.Uppercase ? Core.Lyrics.InlineFormat.Strip(t).ToUpper(CultureInfo.CurrentCulture) : Core.Lyrics.InlineFormat.Strip(t))], theme, weight, style, brush, transWeight, transStyle, tBrush, shadowBrush, align, scale);
        }

        // A song's translation goes line by line: each lyric line with its translated line under it, as in
        // Quelea. With chords on the stage the chord lines already sit between the lyrics, so it stays below.
        List<(int Start, int Length)>? translationRanges = null;
        if (translation is not null && chordRanges is null && !slide.IsProse)
        {
            (mainText, translationRanges) = Interleave(mainText.Split(Environment.NewLine), translation.Split(Environment.NewLine));
            translation = null;
        }

        // Bold, italic, underlined and coloured parts ({b}...{/b}): the tags are taken out and the parts styled.
        IReadOnlyList<Core.Lyrics.FormatSpan> formats = [];
        if (mainText.Contains('{', StringComparison.Ordinal))
        {
            var (plain, spans, map) = Core.Lyrics.InlineFormat.Parse(mainText);
            if (plain.Length != mainText.Length)
            {
                chordRanges = chordRanges?.ConvertAll(r => (map[r.Start], map[r.Start + r.Length] - map[r.Start]));
                translationRanges = translationRanges?.ConvertAll(r => (map[r.Start], map[r.Start + r.Length] - map[r.Start]));
                mainText = plain;
                formats = spans;
            }
        }

        // The translated lines in the interleaved text take the theme's translation font, at 3/4 of the size.
        FormattedText Styled(FormattedText text, double size, bool shadowText = false, bool formatted = true)
        {
            foreach (var f in formatted ? formats : [])
            {
                if (f.Bold)
                {
                    text.SetFontWeight(FontWeight.Bold, f.Start, f.Length);
                }

                if (f.Italic)
                {
                    text.SetFontStyle(FontStyle.Italic, f.Start, f.Length);
                }

                if (f.Underline)
                {
                    text.SetTextDecorations(TextDecorations.Underline, f.Start, f.Length);
                }

                if (f.Color is { } color && !shadowText)
                {
                    text.SetForegroundBrush(new SolidColorBrush(ToColor(color)), f.Start, f.Length);
                }
            }

            if (translationRanges is not null)
            {
                var family = new FontFamily(string.IsNullOrWhiteSpace(theme.TranslateFontFamily) ? "Inter" : theme.TranslateFontFamily + ", Inter");
                foreach (var (start, length) in translationRanges)
                {
                    text.SetFontFamily(family, start, length);
                    text.SetFontSize(Math.Max(1, size * 0.75), start, length);
                    text.SetFontWeight(transWeight, start, length);
                    text.SetFontStyle(transStyle, start, length);
                    if (!shadowText)
                    {
                        text.SetForegroundBrush(tBrush, start, length);
                    }
                }
            }

            return text;
        }

        double lo = _minSize * scale * textScale, hi = (stage ? _maxSize * 1.2 * textScale : _maxSize) * scale;
        // Prose is measured wrapped at the text width (CJK text has no spaces, so it must wrap per
        // character); lyrics are measured unwrapped, with a little slack so rounding never breaks a line.
        var fitText = fitLines is null || chordRanges is not null ? mainText : Core.Lyrics.InlineFormat.Strip(string.Join(Environment.NewLine, fitLines));
        var prose = slide.IsProse;
        var measureWidth = prose ? area.Width : double.PositiveInfinity;
        var slack = area.Width * 0.01;
        bool Fits(double size)
        {
            var m = Styled(Text(fitText, mainFont, size, weight, style, brush, measureWidth, align), size, formatted: fitText == mainText);
            var height = m.Height;
            var width = m.WidthIncludingTrailingWhitespace;
            if (translation is not null)
            {
                var t = Text(translation, theme.TranslateFontFamily, size * 0.75, transWeight, transStyle, tBrush, measureWidth, align);
                height += t.Height + size * 0.4;
                width = Math.Max(width, t.WidthIncludingTrailingWhitespace);
            }

            return (prose || width <= area.Width - slack) && height <= area.Height;
        }

        double mainSize;
        var overflows = false;
        if (Fits(hi))
        {
            mainSize = hi;
        }
        else
        {
            // Even at the smallest size the text is too long: lines wrap, or it runs off the screen.
            overflows = !Fits(lo);
            for (var i = 0; i < 10 && hi - lo > 0.5; i++)
            {
                var mid = (lo + hi) / 2;
                if (Fits(mid))
                {
                    lo = mid;
                }
                else
                {
                    hi = mid;
                }
            }

            mainSize = lo;
        }

        var main = Styled(Text(mainText, mainFont, mainSize, weight, style, brush, area.Width, align), mainSize);
        if (chordRanges is not null)
        {
            foreach (var (start, length) in chordRanges)
            {
                main.SetForegroundBrush(Brushes.Orange, start, length);
            }
        }

        var trans = translation is null ? null : Text(translation, theme.TranslateFontFamily, mainSize * 0.75, transWeight, transStyle, tBrush, area.Width, align);

        var gap = trans is null ? 0 : main.Height * 0.08 + 10 * scale;
        var blockHeight = main.Height + gap + (trans?.Height ?? 0);
        var position = theme.Position == TextPosition.Default ? TextPosition.Middle : theme.Position;
        var top = (int)position switch
        {
            0 or 1 or 2 => area.Top,
            6 or 7 or 8 => area.Bottom - blockHeight,
            _ => area.Top + (area.Height - blockHeight) / 2,
        };

        var items = new List<(FormattedText, Point)> { (main, new Point(area.Left, top)) };
        if (trans is not null)
        {
            items.Add((trans, new Point(area.Left, top + main.Height + gap)));
        }

        if (next is not null)
        {
            items.Add((next, new Point(area.Left, area.Bottom + 20 * scale)));
        }

        if (sectionLabel is not null)
        {
            items.Add((sectionLabel, new Point(area.Left, area.Top - sectionLabel.Height - 12 * scale)));
        }

        List<(FormattedText, Point)>? shadow = null;
        if (!stage && theme.Shadow.Enabled)
        {
            shadow = [(Styled(Text(mainText, theme.FontFamily, mainSize, weight, style, shadowBrush, area.Width, align), mainSize, shadowText: true), new Point(area.Left, top))];
            if (trans is not null)
            {
                shadow.Add((Text(translation!, theme.TranslateFontFamily, mainSize * 0.75, transWeight, transStyle, shadowBrush, area.Width, align),
                    new Point(area.Left, top + main.Height + gap)));
            }
        }

        if (footer is not null)
        {
            items.Add((footer, new Point(margin, bounds.Height - margin * 0.6 - footer.Height)));
        }

        if (heading is not null)
        {
            items.Add((heading, new Point(area.Left, headingTop)));
            if (headingShadow is not null)
            {
                (shadow ??= []).Add((headingShadow, new Point(area.Left, headingTop)));
            }
        }

        return new LayoutCache(items, shadow) { Qr = qr, Overflows = overflows };
    }

    /// <summary>
    /// Whether <paramref name="slide"/>, laid out as the projector would at <paramref name="size"/> with this view's
    /// smallest and largest font size, does not fit even at the smallest size: its lines wrap or run off the screen.
    /// Pictures, videos and music have no text to fit.
    /// </summary>
    public bool Overflows(Slide slide, Theme? theme, Size size)
    {
        ArgumentNullException.ThrowIfNull(slide);
        if (slide.ImagePath is not null || slide.VideoPath is not null || slide.AudioPath is not null || slide.Design is not null || slide.Lines.Count == 0 || size.Width <= 0 || size.Height <= 0)
        {
            return false;
        }

        var (shown, fit) = WithCountdownText(slide);
        return Layout(new Rect(size), shown, fit, theme ?? Core.Themes.Theme.Default, size.Height / DesignHeight, stage: false).Overflows;
    }

    /// <summary>
    /// Texts in columns of equal width at the same size, as Bible translations: the first on the left (on the right
    /// for right-to-left text), each wrapped in its column, the largest size at which all fit. Four go two by two.
    /// </summary>
    private LayoutCache LayoutColumns(Rect bounds, Rect area, double margin, FormattedText? footer, IReadOnlyList<string> texts, Theme theme,
        FontWeight weight, FontStyle style, IBrush brush, FontWeight secondWeight, FontStyle secondStyle, IBrush secondBrush, IBrush shadowBrush, TextAlignment align, double scale)
    {
        var gap = area.Width * 0.04;
        var rows = texts.Count > 3 ? 2 : 1;
        var columns = (texts.Count + rows - 1) / rows;
        var width = (area.Width - gap * (columns - 1)) / columns;
        var rowHeight = (area.Height - gap * (rows - 1)) / rows;
        FormattedText Column(int i, double size, IBrush? one = null) => i == 0
            ? Text(texts[0], theme.FontFamily, size, weight, style, one ?? brush, width, align)
            : Text(texts[i], theme.TranslateFontFamily, size, secondWeight, secondStyle, one ?? secondBrush, width, align);
        bool Fits(double size) => Enumerable.Range(0, texts.Count).All(i => Column(i, size).Height <= rowHeight);

        double lo = _minSize * scale, hi = _maxSize * scale;
        var overflows = false;
        if (Fits(hi))
        {
            lo = hi;
        }
        else
        {
            overflows = !Fits(lo);
            for (var i = 0; i < 10 && hi - lo > 0.5; i++)
            {
                var mid = (lo + hi) / 2;
                if (Fits(mid))
                {
                    lo = mid;
                }
                else
                {
                    hi = mid;
                }
            }
        }

        var laidOut = Enumerable.Range(0, texts.Count).Select(i => Column(i, lo)).ToArray();
        var heights = Enumerable.Range(0, rows).Select(row => laidOut.Skip(row * columns).Take(columns).Max(t => t.Height)).ToArray();
        var height = heights.Sum() + gap * (rows - 1);
        var position = theme.Position == TextPosition.Default ? TextPosition.Middle : theme.Position;
        var top = (int)position switch
        {
            0 or 1 or 2 => area.Top,
            6 or 7 or 8 => area.Bottom - height,
            _ => area.Top + (area.Height - height) / 2,
        };

        // Right-to-left text reads from the right: its first translation goes in the right column.
        var swap = IsRightToLeft(texts[0]);
        Point Origin(int i)
        {
            var column = swap ? columns - 1 - i % columns : i % columns;
            return new Point(area.Left + column * (width + gap), top + (i < columns ? 0 : heights[0] + gap));
        }

        var items = laidOut.Select((t, i) => (t, Origin(i))).ToList();
        List<(FormattedText, Point)>? shadow = null;
        if (theme.Shadow.Enabled)
        {
            shadow = [.. Enumerable.Range(0, texts.Count).Select(i => (Column(i, lo, shadowBrush), Origin(i)))];
        }

        if (footer is not null)
        {
            items.Add((footer, new Point(margin, bounds.Height - margin * 0.6 - footer.Height)));
        }

        return new LayoutCache(items, shadow) { Overflows = overflows };
    }

    /// <summary>
    /// Each lyric line followed by its translated line; translated lines beyond the lyrics come last. Returns the
    /// text and where the translated lines are in it. Empty translated lines are left out.
    /// </summary>
    public static (string Text, List<(int Start, int Length)> Ranges) Interleave(IReadOnlyList<string> lines, IReadOnlyList<string> translation)
    {
        var builder = new System.Text.StringBuilder();
        var ranges = new List<(int Start, int Length)>();
        var first = true;
        void Add(string line)
        {
            if (!first)
            {
                builder.Append(Environment.NewLine);
            }

            first = false;
            builder.Append(line);
        }

        for (var i = 0; i < Math.Max(lines.Count, translation.Count); i++)
        {
            if (i < lines.Count)
            {
                Add(lines[i]);
            }

            if (i < translation.Count && !string.IsNullOrWhiteSpace(translation[i]))
            {
                Add(string.Empty);
                ranges.Add((builder.Length, translation[i].Length));
                builder.Append(translation[i]);
            }
        }

        return (builder.ToString(), ranges);
    }

    private static FormattedText Text(string text, string font, double size, FontWeight weight, FontStyle style, IBrush brush, double maxWidth, TextAlignment align = TextAlignment.Left)
    {
        // Arabic and Hebrew read from the right: the paragraph direction puts punctuation and numbers at the
        // right end, and a theme's Left and Right mean the start and the end of the line.
        var rightToLeft = IsRightToLeft(text);
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, rightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            new Typeface(new FontFamily(string.IsNullOrWhiteSpace(font) ? "Inter" : font + ", Inter"), style, weight), Math.Max(1, size), brush)
        {
            TextAlignment = align switch
            {
                TextAlignment.Left => TextAlignment.Start,
                TextAlignment.Right => TextAlignment.End,
                _ => align,
            },
        };

        // Leave the width unset for "no limit": in Avalonia 12 a MaxTextWidth of 0 lays the text out
        // zero wide, so it measured 0x0 and every slide got the largest font and wrapped.
        if (!double.IsPositiveInfinity(maxWidth))
        {
            ft.MaxTextWidth = Math.Max(1, maxWidth);
        }

        return ft;
    }

    private static Rect Fit(Size image, Rect bounds, bool cover)
    {
        var scale = cover
            ? Math.Max(bounds.Width / image.Width, bounds.Height / image.Height)
            : Math.Min(bounds.Width / image.Width, bounds.Height / image.Height);
        var w = image.Width * scale;
        var h = image.Height * scale;
        return new Rect(bounds.X + (bounds.Width - w) / 2, bounds.Y + (bounds.Height - h) / 2, w, h);
    }

    private static Color ToColor(ThemeColor c) => Color.FromArgb(c.A, c.R, c.G, c.B);

    private void OnImageLoaded(object? sender, string path)
    {
        var theme = SlideTheme;
        if (Slide?.ImagePath == path || LogoPath == path || theme?.BackgroundPath == path || _previous?.Theme?.BackgroundPath == path || _previous?.Slide?.ImagePath == path
            || Uses(Slide) || Uses(_previous?.Slide))
        {
            InvalidateVisual();
        }

        bool Uses(Slide? slide) => slide?.Design?.Elements.Any(e => e.Path == path) == true;
    }

    /// <summary>
    /// Whether text reads from right to left: its first letter with a strong direction is Hebrew, Arabic,
    /// Syriac, Thaana, N'Ko or another right-to-left script.
    /// </summary>
    public static bool IsRightToLeft(string? text)
    {
        foreach (var c in text ?? string.Empty)
        {
            if ((c >= (char)0x0590 && c <= (char)0x08FF) || (c >= (char)0xFB1D && c <= (char)0xFDFF) || (c >= (char)0xFE70 && c <= (char)0xFEFF))
            {
                return true;
            }

            if (char.IsLetter(c))
            {
                return false;
            }
        }

        return false;
    }

    private sealed record Frame(Slide? Slide, Theme? Theme, bool IsBlack, bool HideText, bool ShowLogo);

    private sealed record LayoutCache(List<(FormattedText Text, Point Origin)> Items, List<(FormattedText Text, Point Origin)>? Shadow)
    {
        /// <summary>An announcement's QR code and where it goes.</summary>
        public (Bitmap Image, Rect Box)? Qr { get; init; }

        /// <summary>The size it was laid out for.</summary>
        public Size Size { get; init; }

        /// <summary>The text did not fit even at the smallest font size.</summary>
        public bool Overflows { get; init; }
    }

    // The last QR code drawn, so a link is turned into a picture once.
    private (string Link, Bitmap Image)? _qr;

    private Bitmap QrImage(string link)
    {
        if (_qr is not { } cached || cached.Link != link)
        {
            _qr = (link, Services.QrCode.Bitmap(link));
        }

        return _qr.Value.Image;
    }
}
