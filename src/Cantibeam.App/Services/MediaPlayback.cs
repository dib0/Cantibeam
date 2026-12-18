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

    // libvlc's Stop waits for its decoder and video threads and can take seconds (or hang on some files), so
    // every call that starts or stops playback runs on this queue, in order, and never on the UI thread.
    private readonly Lock _queueGate = new();
    private Task _queue = Task.CompletedTask;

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

    /// <summary>VLC's audio output module, such as "adummy" on a machine without a sound device; null for VLC's choice.</summary>
    public string? AudioOutput { get; init; }

    [ObservableProperty]
    public partial double Volume { get; set; } = 100;

    /// <summary>How long the sound fades out when playback stops, in milliseconds; 0 stops at once.</summary>
    public int FadeOutMilliseconds { get; set; }

    /// <summary>The steps of a fade-out: the volume at each step, from just below <paramref name="volume"/> down to 0.</summary>
    public static IReadOnlyList<int> FadeSteps(int volume, int milliseconds, int stepMilliseconds = 40)
    {
        var steps = Math.Max(1, milliseconds / stepMilliseconds);
        return [.. Enumerable.Range(1, steps).Select(i => (int)Math.Round(volume * (1 - (double)i / steps)))];
    }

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
            if (_player is { IsSeekable: true })
            {
                Enqueue(player => player.Position = (float)Math.Clamp(value, 0, 1));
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

    /// <summary>Completes when the queued start and stop calls have run (tests wait on it).</summary>
    public Task WhenIdle()
    {
        lock (_queueGate)
        {
            return _queue;
        }
    }

    private void Enqueue(Action<MediaPlayer> action)
    {
        if (_player is not { } player)
        {
            return;
        }

        lock (_queueGate)
        {
            _queue = _queue.ContinueWith(
                _ =>
                {
                    try
                    {
                        action(player);
                    }
                    catch (Exception ex) when (ex is VLCException or ObjectDisposedException or InvalidOperationException)
                    {
                        Dispatcher.UIThread.Post(() => UnavailableReason = Loc.T("Video and audio playback is not available:") + " " + ex.Message);
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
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
        var device = Core.Themes.CaptureDevice.FromSource(path);
        // Not known in time (a network share that is gone): libvlc finds out off the UI thread.
        if (device is null && FileProbe.Exists(path) == false)
        {
            UnavailableReason = Loc.F("The file {0} was not found.", Path.GetFileName(path));
            return;
        }

        if (!EnsureInitialised() || _libVlc is null || _player is null)
        {
            return;
        }

        var libVlc = _libVlc;
        var noAudio = NoAudio;
        var volume = (int)Math.Clamp(Volume, 0, 100);
        Enqueue(player =>
        {
            using var media = device is null ? new Media(libVlc, path, FromType.FromPath) : CaptureMedia(libVlc, device);
            if (noAudio)
            {
                media.AddOption(":no-audio");
            }

            player.Media = media;
            player.Volume = volume;
            player.Play();
        });
    }

    // A camera or capture card, opened the way this system does it.
    private static Media CaptureMedia(LibVLC libVlc, string device)
    {
        var (location, options) = Core.Themes.CaptureDevice.Open(device, Core.Themes.CaptureDevice.CurrentPlatform);
        var media = new Media(libVlc, location, FromType.FromLocation);
        foreach (var option in options)
        {
            media.AddOption(option);
        }

        return media;
    }

    public void TogglePause()
    {
        if (_player is null || CurrentPath is null)
        {
            return;
        }

        if (_player.State is VLCState.Ended or VLCState.Stopped)
        {
            Enqueue(player =>
            {
                player.Stop();
                player.Play();
            });
        }
        else
        {
            Enqueue(player => player.SetPause(player.IsPlaying));
        }
    }

    /// <summary>Stops playback and clears the frame.</summary>
    public void Stop()
    {
        var fading = FadeOutMilliseconds > 0 && IsPlaying && !NoAudio;
        CurrentPath = null;
        if (fading)
        {
            // The picture goes at once; the sound fades out first. What is played next waits for the fade.
            var volume = (int)Math.Clamp(Volume, 0, 100);
            var steps = FadeSteps(volume, Math.Min(FadeOutMilliseconds, 5000));
            Enqueue(player =>
            {
                foreach (var step in steps)
                {
                    player.Volume = step;
                    Thread.Sleep(40);
                }

                player.Stop();
                player.Volume = volume;
            });
        }
        else
        {
            Enqueue(player => player.Stop());
        }

        lock (_frameGate)
        {
            ReplaceFrame(null);
        }

        IsPlaying = false;
        _position = 0;
        OnPropertyChanged(nameof(Position));
        TimeText = "0:00 / 0:00";
        FrameReady?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Why video and audio cannot play (loading the player if needed), or null when they can.</summary>
    public string? Availability() => EnsureInitialised() ? null : UnavailableReason;

    private bool EnsureInitialised()
    {
        if (_initialised)
        {
            return _player is not null;
        }

        _initialised = true;
        try
        {
            VlcLibrary.Initialize();
            string[] options = ["--no-video-title-show", "--no-osd", "--quiet"];
            _libVlc = new LibVLC(AudioOutput is null ? options : [.. options, "--aout=" + AudioOutput]);
            _player = new MediaPlayer(_libVlc);
            _player.SetVideoFormatCallbacks(_formatCb, _cleanupCb);
            _player.SetVideoCallbacks(_lockCb, null, _displayCb);
            // Events can arrive after Stop() has already cleared the state: then they no longer count.
            _player.Playing += (_, _) => Dispatcher.UIThread.Post(() => IsPlaying = CurrentPath is not null);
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
                : OperatingSystem.IsMacOS()
                    ? Loc.T("Video and audio need VLC. Download it from videolan.org, put it in Applications, then restart Cantibeam.")
                    : Loc.T("Video and audio playback is not available:") + " " + ex.Message;
            return false;
        }
    }

    private void OnEndReached(object? sender, EventArgs e)
    {
        // libvlc must not be called back from its own event thread.
        if (Loop && _player is not null)
        {
            Enqueue(player =>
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
            if (CurrentPath is null)
            {
                return;
            }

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
            // A looping video comes here again at every loop: the same size keeps the same picture.
            if (Frame is not { } same || same.PixelSize != new PixelSize(w, h))
            {
                ReplaceFrame(new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque));
            }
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

    // Under _frameGate. The old picture is disposed on the UI thread, once drawing that may hold it is done: without
    // this, every loop of a background video left a full-HD picture for the finalizer.
    private void ReplaceFrame(WriteableBitmap? frame)
    {
        var old = Frame;
        Frame = frame;
        if (old is not null && !ReferenceEquals(old, frame))
        {
            Dispatcher.UIThread.Post(old.Dispose, DispatcherPriority.Background);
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
        var player = _player;
        var libVlc = _libVlc;
        Enqueue(p => p.Stop());
        Task closing;
        lock (_queueGate)
        {
            closing = _queue.ContinueWith(
                _ =>
                {
                    player?.Dispose();
                    libVlc?.Dispose();
                },
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
            _queue = closing;
        }

        // Closing Cantibeam: give VLC a moment to stop cleanly, but never hang the exit on it. If it is still
        // running, its video thread may still write into the frame buffer, so that is left for the process exit.
        if (!closing.Wait(TimeSpan.FromSeconds(3)))
        {
            return;
        }

        lock (_frameGate)
        {
            FreeBuffer();
            ReplaceFrame(null);
        }
    }
}
