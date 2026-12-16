using System.Runtime.InteropServices;
using Avalonia.Threading;
using Cantibeam.Core.Captions;
using CommunityToolkit.Mvvm.ComponentModel;
using LibVLCSharp.Shared;

namespace Cantibeam.App.Services;

/// <summary>Records a microphone as 16 kHz 16-bit mono samples.</summary>
public interface IAudioCapture : IDisposable
{
    /// <summary>Starts recording; <paramref name="samples"/> is called from a background thread with each piece.</summary>
    void Start(string? device, Action<short[]> samples);

    void StopRecording();
}

/// <summary>
/// Live captions: what the microphone hears, turned into text by the AI service every few seconds and shown as
/// two lines at the bottom of the projector. Quiet pieces are not sent.
/// </summary>
public sealed partial class LiveCaptions : ObservableObject, IDisposable
{
    private readonly IAudioCapture _capture;
    private readonly Func<byte[], CancellationToken, Task<string>> _transcribe;
    private readonly CaptionLines _lines = new();
    private readonly object _gate = new();
    private readonly List<short> _buffer = [];
    private CancellationTokenSource? _cancel;
    private Task _queue = Task.CompletedTask;

    /// <param name="transcribe">Turns a WAV recording into text; throws <see cref="Ai.AiException"/> when the service cannot.</param>
    public LiveCaptions(IAudioCapture capture, Func<byte[], CancellationToken, Task<string>> transcribe)
    {
        _capture = capture;
        _transcribe = transcribe;
    }

    /// <summary>Seconds of speech sent at a time.</summary>
    public int ChunkSeconds { get; init; } = 4;

    /// <summary>Whether captions are being made.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsShown))]
    public partial bool IsOn { get; private set; }

    /// <summary>The captions now: at most two lines.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsShown))]
    public partial string Text { get; private set; } = string.Empty;

    /// <summary>Whether the projector shows captions now.</summary>
    public bool IsShown => IsOn && Text.Length > 0;

    /// <summary>Reports why captions stopped, in words.</summary>
    public event Action<string>? Problem;

    /// <summary>Each piece of text as it is recognised, on the UI thread.</summary>
    public event Action<string>? Heard;

    /// <summary>Starts listening to the microphone (null or empty for the default one).</summary>
    public void Start(string? microphone)
    {
        if (IsOn)
        {
            return;
        }

        _cancel = new CancellationTokenSource();
        lock (_gate)
        {
            _buffer.Clear();
        }

        _lines.Clear();
        Text = string.Empty;
        IsOn = true;
        try
        {
            _capture.Start(microphone, OnSamples);
        }
        catch (Exception ex) when (ex is VLCException or InvalidOperationException or IOException or DllNotFoundException)
        {
            Stop();
            Problem?.Invoke(Loc.T("The microphone could not be opened:") + " " + ex.Message);
        }
    }

    /// <summary>Stops listening and takes the captions off the projector.</summary>
    public void Stop()
    {
        if (!IsOn)
        {
            return;
        }

        IsOn = false;
        _cancel?.Cancel();
        _capture.StopRecording();
        Text = string.Empty;
    }

    /// <summary>Waits until the pieces sent so far have come back (for tests).</summary>
    public Task WhenIdle()
    {
        lock (_gate)
        {
            return _queue;
        }
    }

    /// <summary>Takes in recorded samples; every <see cref="ChunkSeconds"/> seconds a piece goes to the AI service.</summary>
    public void OnSamples(short[] samples)
    {
        short[]? chunk = null;
        lock (_gate)
        {
            _buffer.AddRange(samples);
            if (_buffer.Count >= SpeechAudio.SampleRate * ChunkSeconds)
            {
                chunk = [.. _buffer];
                _buffer.Clear();
            }
        }

        if (chunk is null || SpeechAudio.Level(chunk) < SpeechAudio.SilenceLevel || _cancel is not { } cancel)
        {
            return;
        }

        var wav = SpeechAudio.Wav(chunk);
        lock (_gate)
        {
            // One piece at a time, in order, so the words come out in the order they were said.
            _queue = _queue.ContinueWith(_ => SendAsync(wav, cancel.Token), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
        }
    }

    private async Task SendAsync(byte[] wav, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        try
        {
            var text = await _transcribe(wav, cancellationToken).ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (IsOn && !cancellationToken.IsCancellationRequested)
                {
                    _lines.Add(text);
                    Text = _lines.Text;
                    Heard?.Invoke(text);
                }
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Ai.AiException ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                Stop();
                Problem?.Invoke(Loc.T("Live captions stopped:") + " " + ex.Message);
            });
        }
    }

    public void Dispose()
    {
        Stop();
        _cancel?.Dispose();
        _capture.Dispose();
    }
}

/// <summary>
/// The computer's default microphone recorded through VLC: WASAPI on Windows, PulseAudio on Linux and AVFoundation
/// on macOS, delivered as 16 kHz mono samples. Which microphone is the default is set in the system's sound settings.
/// </summary>
public sealed class VlcAudioCapture : IAudioCapture
{
    private LibVLC? _libVlc;
    private MediaPlayer? _player;
    private Action<short[]>? _samples;

    // Kept so the garbage collector leaves the callback VLC holds.
    private MediaPlayer.LibVLCAudioPlayCb? _play;

    /// <summary>The VLC address and options that open a microphone on the given system.</summary>
    public static (string Location, IReadOnlyList<string> Options) Open(OSPlatform platform)
    {
        if (platform == OSPlatform.Windows)
        {
            return ("wasapi://", [":live-caching=100"]);
        }

        return (platform == OSPlatform.OSX ? "avaudiocapture://" : "pulse://", [":live-caching=100"]);
    }

    public void Start(string? device, Action<short[]> samples)
    {
        StopRecording();
        _samples = samples;
        LibVLCSharp.Shared.Core.Initialize();
        _libVlc ??= new LibVLC("--no-video", "--quiet");
        _player = new MediaPlayer(_libVlc);
        _play = OnPlay;
        _player.SetAudioFormat("S16N", (uint)SpeechAudio.SampleRate, 1);
        _player.SetAudioCallbacks(_play, null, null, null, null);
        var (location, options) = Open(Core.Themes.CaptureDevice.CurrentPlatform);
        using var media = new Media(_libVlc, location, FromType.FromLocation);
        foreach (var option in options)
        {
            media.AddOption(option);
        }

        _player.Media = media;
        if (!_player.Play())
        {
            throw new InvalidOperationException(Loc.T("VLC could not start recording."));
        }
    }

    private void OnPlay(IntPtr data, IntPtr samples, uint count, long pts)
    {
        var buffer = new short[count];
        Marshal.Copy(samples, buffer, 0, (int)count);
        _samples?.Invoke(buffer);
    }

    public void StopRecording()
    {
        if (_player is { } player)
        {
            _player = null;
            Task.Run(() =>
            {
                player.Stop();
                player.Dispose();
            });
        }
    }

    public void Dispose()
    {
        StopRecording();
        _libVlc?.Dispose();
        _libVlc = null;
    }
}
