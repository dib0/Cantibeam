using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using LibVLCSharp.Shared;

namespace Cantibeam.App.Services;

/// <summary>
/// Plays the live video or audio with VLC (libvlc). Video frames are decoded into memory and copied
/// into <see cref="Frame"/>, which the slide renderer draws, so fades, black screen, notices and the
/// live preview all work over video. libvlc is loaded on first use; on Linux it comes from the system.
/// </summary>
public sealed partial class MediaPlayback : ObservableObject, IDisposable
{
    private const int MaxVideoWidth = 1920;
    private readonly object _frameGate = new();
    private LibVLC? _libVlc;
    private MediaPlayer? _player;
    private bool _initialised;
    private IntPtr _buffer;
    private int _width;
    private int _height;
    private int _framePending;
    private double _position;
    private bool _disposed;

    // Delegates kept in fields so the garbage collector never frees them while libvlc holds them.
    private readonly MediaPlayer.LibVLCVideoFormatCb _formatCb;
    private readonly MediaPlayer.LibVLCVideoCleanupCb _cleanupCb;
    private readonly MediaPlayer.LibVLCVideoLockCb _lockCb;
    private readonly MediaPlayer.LibVLCVideoDisplayCb _displayCb;

    public MediaPlayback()
    {
        _formatCb = OnVideoFormat;
        _cleanupCb = OnVideoCleanup;
        _lockCb = OnLock;
        _displayCb = OnDisplay;
    }

    /// <summary>Raised on the UI thread when a new video frame is in <see cref="Frame"/>.</summary>
    public event EventHandler? FrameReady;

    /// <summary>The latest video frame; null for audio or before the first frame.</summary>
    public WriteableBitmap? Frame { get; private set; }

    public string? CurrentPath { get; private set; }

    /// <summary>Why playback is unavailable (VLC missing), or null when it works.</summary>
    [ObservableProperty]
    public partial string? UnavailableReason { get; private set; }

    [ObservableProperty]
    public partial bool IsPlaying { get; private set; }

    [ObservableProperty]
    public partial string TimeText { get; private set; } = "0:00 / 0:00";

    [ObservableProperty]
    public partial bool Loop { get; set; }

    /// <summary>Picture only: the sound track is not decoded (theme video backgrounds).</summary>
    public bool NoAudio { get; init; }

    [ObservableProperty]
    public partial double Volume { get; set; } = 100;

    /// <summary>Playback position 0-1. Setting it from the UI seeks.</summary>
    public double Position
    {
        get => _position;
        set
        {
            if (Math.Abs(value - _position) < 0.002)
            {
                return;
            }

            _position = value;
            OnPropertyChanged();
            if (_player is { IsSeekable: true } player)
            {
                ThreadPool.QueueUserWorkItem(_ => player.Position = (float)Math.Clamp(value, 0, 1));
            }
        }
    }

    partial void OnVolumeChanged(double value)
    {
        if (_player is { } player)
        {
            player.Volume = (int)Math.Clamp(value, 0, 100);
        }
    }

    /// <summary>Starts playing a file, replacing whatever was playing.</summary>
    public void Play(string path)
    {
        if (string.Equals(path, CurrentPath, StringComparison.Ordinal))
        {
            return;
        }

        Stop();
        CurrentPath = path;
        if (!File.Exists(path))
        {
            UnavailableReason = Loc.F("The file {0} was not found.", Path.GetFileName(path));
            return;
        }

        if (!EnsureInitialised() || _libVlc is null || _player is null)
        {
            return;
        }

        using var media = new Media(_libVlc, path, FromType.FromPath);
        if (NoAudio)
        {
            media.AddOption(":no-audio");
        }

        _player.Media = media;
        _player.Volume = (int)Math.Clamp(Volume, 0, 100);
        _player.Play();
    }

    public void TogglePause()
    {
        if (_player is null || CurrentPath is null)
        {
            return;
        }

        if (_player.State is VLCState.Ended or VLCState.Stopped)
        {
            var player = _player;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                player.Stop();
                player.Play();
            });
        }
        else
        {
            _player.SetPause(_player.IsPlaying);
        }
    }

    /// <summary>Stops playback and clears the frame.</summary>
    public void Stop()
    {
        CurrentPath = null;
        if (_player is { } player)
        {
            player.Stop();
        }

        lock (_frameGate)
        {
            Frame = null;
        }

        IsPlaying = false;
        _position = 0;
        OnPropertyChanged(nameof(Position));
        TimeText = "0:00 / 0:00";
        FrameReady?.Invoke(this, EventArgs.Empty);
    }

    private bool EnsureInitialised()
    {
        if (_initialised)
        {
            return _player is not null;
        }

        _initialised = true;
        try
        {
            LibVLCSharp.Shared.Core.Initialize();
            _libVlc = new LibVLC("--no-video-title-show", "--no-osd", "--quiet");
            _player = new MediaPlayer(_libVlc);
            _player.SetVideoFormatCallbacks(_formatCb, _cleanupCb);
            _player.SetVideoCallbacks(_lockCb, null, _displayCb);
            _player.Playing += (_, _) => Dispatcher.UIThread.Post(() => IsPlaying = true);
            _player.Paused += (_, _) => Dispatcher.UIThread.Post(() => IsPlaying = false);
            _player.Stopped += (_, _) => Dispatcher.UIThread.Post(() => IsPlaying = false);
            _player.EndReached += OnEndReached;
            _player.TimeChanged += OnTimeChanged;
            UnavailableReason = null;
            return true;
        }
        catch (Exception ex) when (ex is VLCException or DllNotFoundException or BadImageFormatException or InvalidOperationException or TypeInitializationException)
        {
            UnavailableReason = OperatingSystem.IsLinux()
                ? Loc.T("Video and audio need VLC. Install it with your package manager (for example: sudo apt install vlc), then restart Cantibeam.")
                : Loc.T("Video and audio playback is not available:") + " " + ex.Message;
            return false;
        }
    }

    private void OnEndReached(object? sender, EventArgs e)
    {
        // libvlc must not be called back from its own event thread.
        var player = _player;
        if (Loop && player is not null)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                player.Stop();
                player.Play();
            });
        }
        else
        {
            Dispatcher.UIThread.Post(() => IsPlaying = false);
        }
    }

    private void OnTimeChanged(object? sender, MediaPlayerTimeChangedEventArgs e)
    {
        // The player's length is unknown for the first moments of playback; the media's duration is known earlier.
        var length = _player?.Length ?? 0;
        if (length <= 0)
        {
            length = _player?.Media?.Duration ?? 0;
        }

        var position = length > 0 ? (double)e.Time / length : 0;
        var text = $"{Format(e.Time)} / {Format(length)}";
        Dispatcher.UIThread.Post(() =>
        {
            _position = position;
            OnPropertyChanged(nameof(Position));
            TimeText = text;
        });
    }

    private static string Format(long milliseconds)
    {
        var t = TimeSpan.FromMilliseconds(Math.Max(0, milliseconds));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss", System.Globalization.CultureInfo.InvariantCulture) : t.ToString(@"m\:ss", System.Globalization.CultureInfo.InvariantCulture);
    }

    // ---- Video callbacks (libvlc's decoding thread) ----

    private uint OnVideoFormat(ref IntPtr opaque, IntPtr chroma, ref uint width, ref uint height, ref uint pitches, ref uint lines)
    {
        // 32-bit BGRX, scaled down to at most 1920 wide: projector resolution, and a bound on memory.
        var w = (int)width;
        var h = (int)height;
        if (w > MaxVideoWidth)
        {
            h = (int)Math.Round(h * (double)MaxVideoWidth / w);
            w = MaxVideoWidth;
        }

        w = Math.Max(2, w & ~1);
        h = Math.Max(2, h & ~1);
        Marshal.Copy("RV32"u8.ToArray(), 0, chroma, 4);
        width = (uint)w;
        height = (uint)h;
        pitches = (uint)(w * 4);
        lines = (uint)h;

        lock (_frameGate)
        {
            FreeBuffer();
            _buffer = Marshal.AllocHGlobal(w * 4 * h);
            _width = w;
            _height = h;
            Frame = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        }

        return 1;
    }

    private void OnVideoCleanup(ref IntPtr opaque)
    {
        lock (_frameGate)
        {
            FreeBuffer();
        }
    }

    private IntPtr OnLock(IntPtr opaque, IntPtr planes)
    {
        Marshal.WriteIntPtr(planes, _buffer);
        return IntPtr.Zero;
    }

    private unsafe void OnDisplay(IntPtr opaque, IntPtr picture)
    {
        lock (_frameGate)
        {
            if (Frame is not { } frame || _buffer == IntPtr.Zero)
            {
                return;
            }

            using var target = frame.Lock();
            var rowBytes = _width * 4;
            for (var y = 0; y < _height; y++)
            {
                Buffer.MemoryCopy((byte*)_buffer + y * rowBytes, (byte*)target.Address + y * target.RowBytes, target.RowBytes, rowBytes);
            }
        }

        // At most one repaint request in flight: frames that arrive faster than the UI draws are skipped.
        if (Interlocked.Exchange(ref _framePending, 1) == 0)
        {
            Dispatcher.UIThread.Post(() =>
            {
                Interlocked.Exchange(ref _framePending, 0);
                FrameReady?.Invoke(this, EventArgs.Empty);
            }, DispatcherPriority.Render);
        }
    }

    private void FreeBuffer()
    {
        if (_buffer != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_buffer);
            _buffer = IntPtr.Zero;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _player?.Stop();
        _player?.Dispose();
        _libVlc?.Dispose();
        lock (_frameGate)
        {
            FreeBuffer();
            Frame = null;
        }
    }
}
