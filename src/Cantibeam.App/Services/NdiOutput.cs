using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Cantibeam.App.Controls;
using Cantibeam.App.ViewModels;

namespace Cantibeam.App.Services;

/// <summary>
/// Sends the projector picture, or that of output 2 with its own look, over the network as an NDI source,
/// for OBS, vMix, streaming PCs and NDI monitors. The picture is drawn off screen at 1920x1080 by the same
/// controls the projector uses, so it matches the projector, notices and logo included, even when no
/// projector is open.
/// </summary>
public sealed unsafe class NdiOutput : IDisposable
{
    private const int Width = 1920;
    private const int Height = 1080;
    private const int FramesPerSecond = 30;
    private static readonly TimeSpan IdleInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(1000.0 / FramesPerSecond - 8);

    private readonly Panel _host;
    private readonly MainWindowViewModel _viewModel;
    private readonly Panel _picture;
    private readonly RenderTargetBitmap _bitmap;
    private readonly DispatcherTimer _timer;
    private readonly byte*[] _buffers = new byte*[2];
    private readonly int _stride = Width * 4;
    private readonly bool _transparent;
    private nint _sender;
    private int _next;
    private DateTime _busyUntil;
    private DateTime _lastSent;

    // Not covered: runs only with the NDI runtime installed, which tests and CI do not have.
    [System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
    private NdiOutput(Panel host, MainWindowViewModel viewModel, string name, bool output2, bool transparent)
    {
        _host = host;
        _viewModel = viewModel;
        _transparent = transparent;
        _sender = NdiNative.CreateSender(name);
        if (_sender == 0)
        {
            throw new InvalidOperationException(Loc.T("NDI could not create the source."));
        }

        _picture = BuildPicture(viewModel, output2, transparent);
        host.Children.Add(_picture);
        _bitmap = new RenderTargetBitmap(new PixelSize(Width, Height), new Vector(96, 96));
        for (var i = 0; i < _buffers.Length; i++)
        {
            _buffers[i] = (byte*)NativeMemory.AllocZeroed((nuint)(_stride * Height));
        }

        viewModel.PropertyChanged += OnChanged;
        viewModel.Live.PropertyChanged += OnChanged;
        viewModel.Output2.PropertyChanged += OnChanged;
        viewModel.LiveControl.Playback.FrameReady += OnFrame;
        viewModel.LiveControl.BackgroundPlayback.FrameReady += OnFrame;
        ImageCache.ImageLoaded += OnImageLoaded;
        _busyUntil = DateTime.UtcNow.AddSeconds(1);
        // Windows timers tick in steps of about 15.6 ms, so a 33 ms timer would give 21 frames a
        // second; a fast timer that sends once a frame is (nearly) due keeps close to 30.
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(5), DispatcherPriority.Render, (_, _) => Tick());
        _timer.Start();
    }

    /// <summary>
    /// Starts sending under the given source name, the picture of output 2 when <paramref name="output2"/> is set,
    /// and without a background when <paramref name="transparent"/> is set;
    /// returns null and a reason when NDI is not available.
    /// </summary>
    public static (NdiOutput? Output, string? Problem) Start(Panel host, MainWindowViewModel viewModel, string name, bool output2 = false, bool transparent = false)
    {
        if (NdiNative.Load() is { } problem)
        {
            return (null, problem);
        }

        try
        {
            return (new NdiOutput(host, viewModel, string.IsNullOrWhiteSpace(name) ? "Cantibeam" : name.Trim(), output2, transparent), null);
        }
        catch (InvalidOperationException ex)
        {
            return (null, ex.Message);
        }
    }

    // Not covered: runs only with the NDI runtime installed, which tests and CI do not have.
    [System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
    public void Dispose()
    {
        _timer.Stop();
        _viewModel.PropertyChanged -= OnChanged;
        _viewModel.Live.PropertyChanged -= OnChanged;
        _viewModel.Output2.PropertyChanged -= OnChanged;
        _viewModel.LiveControl.Playback.FrameReady -= OnFrame;
        _viewModel.LiveControl.BackgroundPlayback.FrameReady -= OnFrame;
        ImageCache.ImageLoaded -= OnImageLoaded;
        _host.Children.Remove(_picture);
        if (_sender != 0)
        {
            // Waits until NDI no longer reads the buffers, so they can be freed.
            NdiNative.DestroySender(_sender);
            _sender = 0;
        }

        for (var i = 0; i < _buffers.Length; i++)
        {
            NativeMemory.Free(_buffers[i]);
            _buffers[i] = null;
        }

        _bitmap.Dispose();
    }

    // Not covered: runs only with the NDI runtime installed, which tests and CI do not have.
    [System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
    private static Panel BuildPicture(MainWindowViewModel viewModel, bool output2, bool transparent)
    {
        var slide = new SlideView { ShowMediaLabels = false, IsTransparent = transparent };
        Bind(slide, SlideView.SlideProperty, "Live.CurrentSlide");
        Bind(slide, SlideView.SlideThemeProperty, output2 ? "Output2." + nameof(Output2ViewModel.Theme) : "Live.Theme");
        Bind(slide, SlideView.IsBlackProperty, output2 ? "Output2." + nameof(Output2ViewModel.IsBlack) : "LiveControl." + nameof(LiveController.IsBlack));
        Bind(slide, SlideView.HideTextProperty, output2 ? "Output2." + nameof(Output2ViewModel.HideText) : "LiveControl." + nameof(LiveController.IsTextHidden));
        Bind(slide, SlideView.HideBackgroundProperty, "LiveControl." + nameof(LiveController.IsBackgroundHidden));
        Bind(slide, SlideView.ShowLogoProperty, output2 ? "Output2." + nameof(Output2ViewModel.ShowLogo) : "LiveControl." + nameof(LiveController.IsLogoShown));
        Bind(slide, SlideView.LogoPathProperty, nameof(MainWindowViewModel.LogoPath));
        Bind(slide, SlideView.LogoSizePercentProperty, nameof(MainWindowViewModel.LogoSizePercent));
        Bind(slide, SlideView.TimerStartProperty, "LiveControl." + nameof(LiveController.LiveStartedAt));
        Bind(slide, SlideView.FieldSourceProperty, nameof(MainWindowViewModel.Stage));
        Bind(slide, SlideView.PlaybackProperty, "LiveControl." + nameof(LiveController.Playback));
        Bind(slide, SlideView.BackgroundPlaybackProperty, "LiveControl." + nameof(LiveController.BackgroundPlayback));
        Bind(slide, SlideView.FadeMillisecondsProperty, nameof(MainWindowViewModel.FadeMilliseconds));
        Bind(slide, SlideView.MinFontSizeProperty, nameof(MainWindowViewModel.MinFontSize));
        Bind(slide, SlideView.MaxFontSizeProperty, nameof(MainWindowViewModel.MaxFontSize));
        var notices = new NoticeOverlay();
        Bind(notices, NoticeOverlay.BoardProperty, nameof(MainWindowViewModel.Notices));
        notices.Bind(Visual.IsVisibleProperty, new Binding("!LiveControl." + nameof(LiveController.AreNoticesHidden)));

        // Kept in the main window, inside a zero-sized clipped host: attached, so its timers and
        // animations run, but never visible there.
        return new Panel
        {
            Width = Width,
            Height = Height,
            Background = transparent ? Brushes.Transparent : Brushes.Black,
            IsHitTestVisible = false,
            DataContext = viewModel,
            Children = { slide, notices },
        };
    }

    // Not covered: runs only with the NDI runtime installed, which tests and CI do not have.
    [System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
    private static void Bind(AvaloniaObject target, AvaloniaProperty property, string path) =>
        target.Bind(property, new Binding(path) { Mode = BindingMode.OneWay });

    // Not covered: runs only with the NDI runtime installed, which tests and CI do not have.
    [System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
    private void OnChanged(object? sender, PropertyChangedEventArgs e) => MarkBusy();

    // Not covered: runs only with the NDI runtime installed, which tests and CI do not have.
    [System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
    private void OnImageLoaded(object? sender, string path) => MarkBusy();

    // Video frames arrive on VLC's thread; the next tick picks them up.
    // Not covered: runs only with the NDI runtime installed, which tests and CI do not have.
    [System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
    private void OnFrame(object? sender, EventArgs e) => _busyUntil = DateTime.UtcNow.AddMilliseconds(200);

    /// <summary>
    /// Avalonia's pixels have their colour already multiplied by their opacity; NDI wants the full colour with the
    /// opacity beside it. Without this, soft letter edges get a dark rim over the camera picture.
    /// </summary>
    public static void Straighten(Span<byte> pixels)
    {
        for (var i = 0; i + 3 < pixels.Length; i += 4)
        {
            int opacity = pixels[i + 3];
            if (opacity is 0 or 255)
            {
                continue;
            }

            for (var k = 0; k < 3; k++)
            {
                pixels[i + k] = (byte)Math.Min(255, (pixels[i + k] * 255 + opacity / 2) / opacity);
            }
        }
    }

    /// <summary>Something changed: send every frame until any crossfade has finished.</summary>
    // Not covered: runs only with the NDI runtime installed, which tests and CI do not have.
    [System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
    private void MarkBusy() => _busyUntil = DateTime.UtcNow.AddMilliseconds(Math.Max(_viewModel.FadeMilliseconds, _viewModel.Live.Theme?.FadeMilliseconds ?? 0) + 300);

    // Not covered: runs only with the NDI runtime installed, which tests and CI do not have.
    [System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
    private void Tick()
    {
        if (_sender == 0)
        {
            return;
        }

        var now = DateTime.UtcNow;
        var moving = now < _busyUntil
            || _viewModel.Notices.Current is not null
            || _viewModel.Live.CurrentSlide?.Countdown is not null;
        if (now - _lastSent < (moving ? FrameInterval : IdleInterval))
        {
            return;
        }

        _lastSent = now;
        _bitmap.Render(_picture);

        // NDI may still read the buffer sent last time; the other one is free to fill.
        var buffer = _buffers[_next];
        _next = 1 - _next;
        _bitmap.CopyPixels(new PixelRect(0, 0, Width, Height), (nint)buffer, _stride * Height, _stride);
        if (_transparent)
        {
            Straighten(new Span<byte>(buffer, _stride * Height));
        }

        var isRgba = _bitmap.Format == PixelFormat.Rgba8888;
        var frame = new NdiNative.VideoFrame
        {
            XRes = Width,
            YRes = Height,
            FourCc = (_transparent || NdiNative.IsFirstGeneration, isRgba) switch
            {
                (true, true) => NdiNative.FourCcRgba,
                (true, false) => NdiNative.FourCcBgra,
                (false, true) => NdiNative.FourCcRgbx,
                _ => NdiNative.FourCcBgrx,
            },
            FrameRateN = FramesPerSecond,
            FrameRateD = 1,
            PictureAspectRatio = (float)Width / Height,
            FrameFormat = 1,
            Timecode = long.MaxValue,
            Data = (nint)buffer,
            LineStride = _stride,
        };
        NdiNative.SendVideoAsync(_sender, &frame);
    }
}
