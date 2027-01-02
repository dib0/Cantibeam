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
/// The microphone, shared by everything that listens: it is opened once, however many parts of Cantibeam listen,
/// and each piece of speech goes to the AI service once. Quiet pieces are not sent. A piece the service could not
/// turn into text is skipped and listening goes on; only after <see cref="MaxFailures"/> in a row it stops. When
/// the service answers slower than people speak, the oldest waiting pieces are left out, so the text never runs
/// further behind than a few pieces.
/// </summary>
public sealed class SharedMicrophone : IDisposable
{
    /// <summary>The pieces that may wait for the AI service; an older one is left out.</summary>
    public const int MaxWaiting = 2;

    /// <summary>The pieces in a row the AI service may fail on before listening stops.</summary>
    public const int MaxFailures = 8;

    private readonly IAudioCapture _capture;
    private readonly Func<byte[], CancellationToken, Task<string>> _transcribe;
    private readonly object _gate = new();
    private readonly List<short> _buffer = [];

    // Who listens, and whether they want the speech as text.
    private readonly Dictionary<object, bool> _users = [];
    private CancellationTokenSource? _cancel;
    private Task _queue = Task.CompletedTask;
    private int _waiting;
    private int _failures;
    private bool _wantsText;

    /// <param name="transcribe">Turns a WAV recording into text; throws <see cref="Ai.AiException"/> when the service cannot.</param>
    public SharedMicrophone(IAudioCapture capture, Func<byte[], CancellationToken, Task<string>> transcribe)
    {
        _capture = capture;
        _transcribe = transcribe;
    }

    /// <summary>Seconds of speech sent at a time.</summary>
    public int ChunkSeconds { get; set; } = 4;

    /// <summary>Whether the microphone is open.</summary>
    public bool IsOn => _users.Count > 0;

    /// <summary>Each piece of text as it is recognised, on the UI thread.</summary>
    public event Action<string>? Heard;

    /// <summary>The sound itself as it is recorded (16 kHz mono), on a background thread.</summary>
    public event Action<short[]>? Samples;

    /// <summary>
    /// Reports a problem in words, on the UI thread. <c>Stopped</c> is true when listening ended with it, for
    /// everyone; false when only a piece was missed.
    /// </summary>
    public event Action<string, bool>? Problem;

    /// <summary>
    /// Starts listening for <paramref name="user"/>; the microphone (null or empty for the default one) is opened
    /// for the first one. <paramref name="text"/> is false for a user that only takes the sound: nothing is sent
    /// to the AI service for such users alone. False when the microphone could not be opened, after
    /// <see cref="Problem"/> said why.
    /// </summary>
    public bool Hold(object user, string? microphone, bool text = true)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (_users.Count > 0)
        {
            _users[user] = text;
            _wantsText = _users.ContainsValue(true);
            return true;
        }

        _cancel?.Dispose();
        _cancel = new CancellationTokenSource();
        lock (_gate)
        {
            _buffer.Clear();
        }

        _failures = 0;
        _users[user] = text;
        _wantsText = text;
        try
        {
            _capture.Start(microphone, OnSamples);
            return true;
        }
        catch (Exception ex) when (ex is VLCException or InvalidOperationException or IOException or DllNotFoundException)
        {
            StopAll();
            Problem?.Invoke(Loc.T("The microphone could not be opened:") + " " + ex.Message, true);
            return false;
        }
    }

    /// <summary>Stops listening for <paramref name="user"/>; the microphone closes when nobody listens any more.</summary>
    public void Release(object user)
    {
        if (!_users.Remove(user))
        {
            return;
        }

        _wantsText = _users.ContainsValue(true);
        if (_users.Count == 0)
        {
            _cancel?.Cancel();
            _capture.StopRecording();
        }
    }

    private void StopAll()
    {
        _users.Clear();
        _wantsText = false;
        _cancel?.Cancel();
        _capture.StopRecording();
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
        if (_cancel is not { IsCancellationRequested: false } cancel)
        {
            return;
        }

        Samples?.Invoke(samples);
        if (!_wantsText)
        {
            return;
        }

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

        if (chunk is null || SpeechAudio.Level(chunk) < SpeechAudio.SilenceLevel)
        {
            return;
        }

        var wav = SpeechAudio.Wav(chunk);
        lock (_gate)
        {
            // One piece at a time, in order, so the words come out in the order they were said.
            _waiting++;
            _queue = _queue.ContinueWith(_ => SendAsync(wav, cancel.Token), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
        }
    }

    private async Task SendAsync(byte[] wav, CancellationToken cancellationToken)
    {
        bool late;
        lock (_gate)
        {
            // The service is slower than the speaker: what was said longest ago is left out, not what is said now.
            late = --_waiting >= MaxWaiting;
        }

        if (late || cancellationToken.IsCancellationRequested)
        {
            return;
        }

        try
        {
            var text = await _transcribe(wav, cancellationToken).ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (!cancellationToken.IsCancellationRequested)
                {
                    _failures = 0;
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
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                // One failed piece (a busy service, a moment without a connection) must not end it for the rest of
                // the service; a service that keeps failing is not asked for ever.
                if (++_failures >= MaxFailures)
                {
                    StopAll();
                    Problem?.Invoke(Loc.T("Listening to the microphone stopped:") + " " + ex.Message, true);
                }
                else if (_failures == 1)
                {
                    Problem?.Invoke(Loc.T("A piece of speech was missed, listening goes on:") + " " + ex.Message, false);
                }
            });
        }
    }

    public void Dispose()
    {
        StopAll();
        _cancel?.Dispose();
        _capture.Dispose();
    }
}

/// <summary>
/// Live captions: what the microphone hears, turned into text by the AI service every few seconds and shown as
/// two lines at the bottom of the projector.
/// </summary>
public sealed partial class LiveCaptions : ObservableObject, IDisposable
{
    private readonly CaptionLines _lines = new();
    private readonly bool _owns;

    /// <summary>Captions of a microphone of their own; <paramref name="transcribe"/> turns a WAV recording into text.</summary>
    public LiveCaptions(IAudioCapture capture, Func<byte[], CancellationToken, Task<string>> transcribe)
        : this(new SharedMicrophone(capture, transcribe)) => _owns = true;

    /// <summary>Captions of a microphone that is shared with other listeners.</summary>
    public LiveCaptions(SharedMicrophone speech)
    {
        ArgumentNullException.ThrowIfNull(speech);
        Speech = speech;
        speech.Heard += OnHeard;
        speech.Problem += OnProblem;
    }

    /// <summary>The microphone the captions listen to.</summary>
    public SharedMicrophone Speech { get; }

    /// <summary>Seconds of speech sent at a time.</summary>
    public int ChunkSeconds
    {
        get => Speech.ChunkSeconds;
        init => Speech.ChunkSeconds = value;
    }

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

    /// <summary>Reports a missed piece, or why captions stopped, in words.</summary>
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

        _lines.Clear();
        Text = string.Empty;
        IsOn = true;
        Speech.Hold(this, microphone); // A microphone that does not open is reported through OnProblem.
    }

    /// <summary>Stops listening and takes the captions off the projector.</summary>
    public void Stop()
    {
        if (!IsOn)
        {
            return;
        }

        IsOn = false;
        Speech.Release(this);
        Text = string.Empty;
    }

    /// <summary>Waits until the pieces sent so far have come back (for tests).</summary>
    public Task WhenIdle() => Speech.WhenIdle();

    /// <summary>Takes in recorded samples (for tests).</summary>
    public void OnSamples(short[] samples) => Speech.OnSamples(samples);

    private void OnHeard(string text)
    {
        if (IsOn)
        {
            _lines.Add(text);
            Text = _lines.Text;
            Heard?.Invoke(text);
        }
    }

    private void OnProblem(string message, bool stopped)
    {
        if (!IsOn)
        {
            return;
        }

        if (stopped)
        {
            IsOn = false;
            Text = string.Empty;
        }

        Problem?.Invoke(message);
    }

    public void Dispose()
    {
        Stop();
        Speech.Heard -= OnHeard;
        Speech.Problem -= OnProblem;
        if (_owns)
        {
            Speech.Dispose();
        }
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
        VlcLibrary.Initialize();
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
