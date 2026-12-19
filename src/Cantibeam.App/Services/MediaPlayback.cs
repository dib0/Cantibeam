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
    private VideoTarget? _target;
    private int _framePending;
    private double _position;

    // In milliseconds, as VLC last reported it; 0 while it is not known.
    private long _length;
    private bool _disposed;

    // libvlc's Stop waits for its decoder and video threads and can take seconds (or hang on some files), so
    // every call that starts or stops playback runs on this queue, in order, and never on the UI thread.
    private readonly Lock _queueGate = new();
    private Task _queue = Task.CompletedTask;

    // If a call hangs anyway, the player is replaced (see RecoverFromHang). Calls queued for a replaced player are
    // dropped: each carries the generation of the player it was meant for. _busySince is when the running call began.
    private int _generation;
    private long _busySince;
    private bool _hangCheckPending;

    // Replaced players and their frame targets are never disposed (a thread is stuck in them) and stay referenced, so
    // the garbage collector frees neither them nor the callbacks libvlc may still call.
    private readonly List<object> _abandoned = [];

    /// <summary>How long one start, stop or seek may take before the player is taken for hung and replaced.</summary>
    public TimeSpan HangLimit { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Raised on the UI thread when a hung player was replaced by a new one.</summary>
    public event EventHandler? Restarted;

    /// <summary>How long the player has been busy with one call now; zero when it is idle.</summary>
    public TimeSpan BusyFor => Interlocked.Read(ref _busySince) is var since and not 0
        ? TimeSpan.FromMilliseconds(Math.Max(0, Environment.TickCount64 - since))
        : TimeSpan.Zero;

    /// <summary>When a hung player was last replaced (UTC), or null.</summary>
    public DateTime? LastRestart { get; private set; }

    /// <summary>Raised on the UI thread when a new video frame is in <see cref="Frame"/>.</summary>
    public event EventHandler? FrameReady;

    /// <summary>Raised on the UI thread with its path when a file played to its end and does not repeat.</summary>
    public event EventHandler<string>? Ended;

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

    /// <summary>Sound only: a cover picture in a music file is not shown.</summary>
    public bool AudioOnly { get; init; }

    /// <summary>The sound device to play through, as VLC names it; null for the system's own choice.</summary>
    public string? SoundDevice
    {
        get;
        set
        {
            value = string.IsNullOrWhiteSpace(value) ? null : value;
            if (field != value)
            {
                field = value;
                Enqueue(player => player.SetOutputDevice(value ?? string.Empty));
            }
        }
    }

    /// <summary>The sound devices of this computer, as VLC names them and as people know them; none without VLC. Loads VLC: not for the UI thread.</summary>
    public static IReadOnlyList<(string Id, string Name)> SoundDevices()
    {
        try
        {
            VlcLibrary.Initialize();
            using var vlc = new LibVLC("--quiet");
            using var player = new MediaPlayer(vlc);
            return [.. player.AudioOutputDeviceEnum.Where(d => !string.IsNullOrEmpty(d.DeviceIdentifier)).Select(d => (d.DeviceIdentifier, d.Description))];
        }
        catch (Exception ex) when (ex is VLCException or DllNotFoundException or BadImageFormatException or InvalidOperationException or TypeInitializationException)
        {
            return [];
        }
    }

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

    internal void Enqueue(Action<MediaPlayer> action)
    {
        if (_player is not { } player)
        {
            return;
        }

        var generation = Volatile.Read(ref _generation);
        lock (_queueGate)
        {
            _queue = _queue.ContinueWith(
                _ =>
                {
                    if (generation != Volatile.Read(ref _generation))
                    {
                        return; // Meant for a player that hung and was replaced.
                    }

                    Interlocked.Exchange(ref _busySince, Environment.TickCount64);
                    try
                    {
                        action(player);
                    }
                    catch (Exception ex) when (ex is VLCException or ObjectDisposedException or InvalidOperationException)
                    {
                        Dispatcher.UIThread.Post(() => UnavailableReason = Loc.T("Video and audio playback is not available:") + " " + ex.Message);
                    }
                    finally
                    {
                        if (generation == Volatile.Read(ref _generation))
                        {
                            Interlocked.Exchange(ref _busySince, 0);
                        }
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
        }

        Dispatcher.UIThread.Post(ScheduleHangCheck);
    }

    // ---- Hung player ----

    private void ScheduleHangCheck()
    {
        if (_hangCheckPending || _disposed)
        {
            return;
        }

        _hangCheckPending = true;
        DispatcherTimer.RunOnce(CheckHung, HangLimit / 3);
    }

    private void CheckHung()
    {
        _hangCheckPending = false;
        if (_disposed)
        {
            return;
        }

        var since = Interlocked.Read(ref _busySince);
        if (since != 0 && Environment.TickCount64 - since >= HangLimit.TotalMilliseconds)
        {
            RecoverFromHang();
        }
        else if (!WhenIdle().IsCompleted)
        {
            ScheduleHangCheck();
        }
    }

    // libvlc's Stop can hang on some files and devices, and every later call would wait behind it: no video or sound
    // for the rest of the service. The hung player is left to itself and a new one takes over, playing what should
    // be playing now.
    private void RecoverFromHang()
    {
        if (_libVlc is not { } libVlc || _player is not { } hung)
        {
            return;
        }

        lock (_frameGate)
        {
            if (_target is not null)
            {
                _abandoned.Add(_target);
            }

            ReplaceFrame(null);
        }

        _abandoned.Add(hung);
        lock (_queueGate)
        {
            _player = CreatePlayer(libVlc);
            _queue = Task.CompletedTask;
        }

        Interlocked.Exchange(ref _busySince, 0);
        IsPlaying = false;
        LastRestart = DateTime.UtcNow;
        Restarted?.Invoke(this, EventArgs.Empty);
        if (CurrentPath is { } path)
        {
            CurrentPath = null;
            Play(path);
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
        var isStream = Core.Schedules.WebItem.IsStream(path);
        if (device is null && !isStream && FileProbe.Exists(path) == false)
        {
            UnavailableReason = Loc.F("The file {0} was not found.", Path.GetFileName(path));
            return;
        }

        if (!EnsureInitialised() || _libVlc is null || _player is null)
        {
            return;
        }

        UnavailableReason = null; // Of an earlier file.
        var libVlc = _libVlc;
        var noAudio = NoAudio;
        var audioOnly = AudioOnly;
        var soundDevice = SoundDevice;
        var volume = (int)Math.Clamp(Volume, 0, 100);
        Enqueue(player =>
        {
            using var media = device is null ? new Media(libVlc, path, isStream ? FromType.FromLocation : FromType.FromPath) : CaptureMedia(libVlc, device);
            if (noAudio)
            {
                media.AddOption(":no-audio");
            }

            if (audioOnly)
            {
                media.AddOption(":no-video");
            }

            Interlocked.Exchange(ref _length, 0);
            player.Media = media;
            player.Volume = volume;
            if (soundDevice is not null && !noAudio)
            {
                player.SetOutputDevice(soundDevice);
            }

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

    /// <summary>Pauses, or goes on; unlike <see cref="TogglePause"/> it does nothing when that is already so.</summary>
    public void SetPaused(bool isPaused)
    {
        if (CurrentPath is not null)
        {
            Enqueue(player =>
            {
                // VLC stops what it cannot pause (a live stream).
                if (!isPaused || player.CanPause)
                {
                    player.SetPause(isPaused);
                }
            });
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
            _player = CreatePlayer(_libVlc);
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

    // A player whose video goes into a frame target of its own; its events count only while it is the current one.
    private MediaPlayer CreatePlayer(LibVLC libVlc)
    {
        var generation = Interlocked.Increment(ref _generation);
        bool Current() => generation == Volatile.Read(ref _generation);
        var target = new VideoTarget(this);
        var player = new MediaPlayer(libVlc);
        player.SetVideoFormatCallbacks(target.FormatCallback, target.CleanupCallback);
        player.SetVideoCallbacks(target.LockCallback, null, target.DisplayCallback);

        // Events can arrive after Stop() has already cleared the state: then they no longer count.
        player.Playing += (_, _) => Dispatcher.UIThread.Post(() => IsPlaying = Current() && CurrentPath is not null);
        player.Paused += (_, _) => Dispatcher.UIThread.Post(() => IsPlaying = IsPlaying && !Current());
        player.Stopped += (_, _) => Dispatcher.UIThread.Post(() => IsPlaying = IsPlaying && !Current());
        player.EndReached += (sender, e) =>
        {
            if (Current())
            {
                OnEndReached(sender, e);
            }
        };
        player.LengthChanged += (_, e) =>
        {
            if (Current())
            {
                Interlocked.Exchange(ref _length, e.Length);
            }
        };
        player.TimeChanged += (sender, e) =>
        {
            if (Current())
            {
                OnTimeChanged(sender, e);
            }
        };
        lock (_frameGate)
        {
            _target = target;
        }

        return player;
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
            var generation = Volatile.Read(ref _generation);
            var path = CurrentPath;
            Dispatcher.UIThread.Post(() =>
            {
                IsPlaying = false;
                // Something else may have been started since: then this end no longer counts.
                if (path is not null && generation == Volatile.Read(ref _generation) && string.Equals(path, CurrentPath, StringComparison.Ordinal))
                {
                    Ended?.Invoke(this, path);
                }
            });
        }
    }

    private void OnTimeChanged(object? sender, MediaPlayerTimeChangedEventArgs e)
    {
        // Never ask the player itself here: Stop holds its lock while it waits for this thread, and both would hang.
        var length = Interlocked.Read(ref _length);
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

    // Where one player's video frames go: a buffer of its own, copied into Frame only while it is the current player.
    // A replaced (hung) player may still call these later, so it must never write into another player's buffer.
    private sealed class VideoTarget
    {
        private readonly MediaPlayback _owner;
        private IntPtr _buffer;
        private int _width;
        private int _height;

        public VideoTarget(MediaPlayback owner)
        {
            _owner = owner;
            FormatCallback = OnVideoFormat;
            CleanupCallback = OnVideoCleanup;
            LockCallback = OnLock;
            DisplayCallback = OnDisplay;
        }

        // Delegates kept in fields so the garbage collector never frees them while libvlc holds them.
        public MediaPlayer.LibVLCVideoFormatCb FormatCallback { get; }

        public MediaPlayer.LibVLCVideoCleanupCb CleanupCallback { get; }

        public MediaPlayer.LibVLCVideoLockCb LockCallback { get; }

        public MediaPlayer.LibVLCVideoDisplayCb DisplayCallback { get; }

        private bool IsCurrent => ReferenceEquals(_owner._target, this);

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

            lock (_owner._frameGate)
            {
                if (!IsCurrent)
                {
                    return 0; // A replaced player gets no video.
                }

                Free();
                _buffer = Marshal.AllocHGlobal(w * 4 * h);
                _width = w;
                _height = h;

                // A looping video comes here again at every loop: the same size keeps the same picture.
                if (_owner.Frame is not { } same || same.PixelSize != new PixelSize(w, h))
                {
                    _owner.ReplaceFrame(new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque));
                }
            }

            return 1;
        }

        private void OnVideoCleanup(ref IntPtr opaque)
        {
            lock (_owner._frameGate)
            {
                Free();
            }
        }

        private IntPtr OnLock(IntPtr opaque, IntPtr planes)
        {
            Marshal.WriteIntPtr(planes, _buffer);
            return IntPtr.Zero;
        }

        private unsafe void OnDisplay(IntPtr opaque, IntPtr picture)
        {
            lock (_owner._frameGate)
            {
                if (!IsCurrent || _owner.Frame is not { } frame || _buffer == IntPtr.Zero)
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
            if (Interlocked.Exchange(ref _owner._framePending, 1) == 0)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    Interlocked.Exchange(ref _owner._framePending, 0);
                    _owner.FrameReady?.Invoke(_owner, EventArgs.Empty);
                }, DispatcherPriority.Render);
            }
        }

        // Under the owner's _frameGate.
        public void Free()
        {
            if (_buffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_buffer);
                _buffer = IntPtr.Zero;
            }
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
            _target?.Free();
            ReplaceFrame(null);
        }
    }
}
