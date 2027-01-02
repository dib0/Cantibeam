using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Avalonia.Threading;
using Cantibeam.Core.Captions;
using Cantibeam.Core.Lyrics;
using Cantibeam.Core.Schedules;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.App.Services;

/// <summary>Turns sound into words on this computer, knowing only the words it is told to listen for.</summary>
public interface IWordRecognizer : IDisposable
{
    /// <summary>Limits what is recognised to these words, and starts listening afresh.</summary>
    void Listen(IReadOnlyCollection<string> words);

    /// <summary>
    /// Takes in sound (16 kHz mono). Gives the words heard since the last pause, all of them each time, and whether
    /// a pause ended them: the next call then starts from nothing.
    /// </summary>
    (string Text, bool Ended) Hear(short[] samples);
}

/// <summary>
/// Follows the singing: listens to the microphone with a speech recogniser that runs on this computer (Vosk), and
/// shows the next slide of the song when the congregation gets there. Nothing is sent anywhere. Optional, and only
/// within a song: it never goes on to the next item of the schedule.
/// </summary>
public sealed partial class SongFollower : ObservableObject, IDisposable
{
    private readonly SharedMicrophone _microphone;
    private readonly Func<string, string, IWordRecognizer> _open;
    private readonly object _gate = new();
    private IWordRecognizer? _recognizer;
    private LyricsFollower? _follower;
    private Channel<short[]>? _sound;
    private int _heard;
    private int _run;

    /// <param name="microphone">The microphone, shared with the live captions.</param>
    /// <param name="open">Opens the recogniser: the folder of the Vosk library and the folder of the speech model.</param>
    public SongFollower(SharedMicrophone microphone, Func<string, string, IWordRecognizer> open)
    {
        ArgumentNullException.ThrowIfNull(microphone);
        _microphone = microphone;
        _open = open;
        microphone.Problem += OnProblem;
    }

    /// <summary>Whether it is following.</summary>
    [ObservableProperty]
    public partial bool IsOn { get; private set; }

    /// <summary>What it is doing, or why it stopped.</summary>
    [ObservableProperty]
    public partial string Status { get; private set; } = string.Empty;

    /// <summary>Raised on the UI thread when the singing reached the next slide.</summary>
    public event Action? Advance;

    /// <summary>The recogniser being opened, and the sound taken in so far; for tests.</summary>
    public Task Working { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Starts following. The speech model takes a moment to open, so that happens in the background; a library or
    /// model that cannot be opened stops it again, and <see cref="Status"/> says why.
    /// </summary>
    public void Start(string libraryFolder, string modelFolder)
    {
        if (IsOn)
        {
            return;
        }

        IsOn = true;
        Status = Loc.T("Opening the speech model...");
        var run = ++_run;
        var sound = Channel.CreateBounded<short[]>(new BoundedChannelOptions(200) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
        _sound = sound;
        Working = Task.Run(async () =>
        {
            IWordRecognizer recognizer;
            try
            {
                recognizer = _open(libraryFolder, modelFolder);
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (run == _run)
                    {
                        Stop();
                        Status = Loc.T("Following the singing could not start:") + " " + ex.Message;
                    }
                });
                return;
            }

            var started = await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (run != _run || !IsOn)
                {
                    return false;
                }

                lock (_gate)
                {
                    _recognizer = recognizer;
                    Apply();
                }

                _microphone.Samples += OnSamples;
                if (!_microphone.Hold(this, null, text: false))
                {
                    return false; // OnProblem said why and stopped it.
                }

                Status = Loc.T("Following the singing.");
                return true;
            });
            if (!started)
            {
                lock (_gate)
                {
                    if (ReferenceEquals(_recognizer, recognizer))
                    {
                        _recognizer = null;
                    }
                }

                recognizer.Dispose();
                return;
            }

            // The recogniser works here, not on the microphone's own thread, which must never be kept waiting.
            await foreach (var samples in sound.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                Take(samples);
            }

            lock (_gate)
            {
                _recognizer = null;
            }

            recognizer.Dispose();
        });
    }

    /// <summary>Stops following.</summary>
    public void Stop()
    {
        if (!IsOn)
        {
            return;
        }

        IsOn = false;
        _run++;
        _microphone.Samples -= OnSamples;
        _microphone.Release(this);
        _sound?.Writer.TryComplete();
        _sound = null;
        Status = string.Empty;
    }

    /// <summary>
    /// Tells it which slide is on the screen and which comes after it; null for anything that is not sung, or the
    /// last slide of a song.
    /// </summary>
    public void Follow(Slide? current, Slide? next)
    {
        lock (_gate)
        {
            _follower = current is null || next is null ? null : new LyricsFollower(current.Lines, next.Lines);
            if (_follower is { CanFollow: false })
            {
                _follower = null;
            }

            Apply();
        }
    }

    // Under the gate: the recogniser listens for the words of the slide being followed.
    private void Apply()
    {
        _heard = 0;
        if (_recognizer is { } recognizer && _follower is { } follower)
        {
            recognizer.Listen(follower.Vocabulary);
        }
    }

    private void OnSamples(short[] samples) => _sound?.Writer.TryWrite(samples);

    private void Take(short[] samples)
    {
        var advance = false;
        lock (_gate)
        {
            if (_recognizer is not { } recognizer || _follower is not { } follower)
            {
                return;
            }

            var (text, ended) = recognizer.Hear(samples);
            var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            // The recogniser gives everything since the last pause each time, and may still change its mind about
            // the last words: only what is new counts.
            var from = Math.Min(_heard, words.Length);
            _heard = ended ? 0 : words.Length;
            if (words.Length > from && follower.Hear(words.Skip(from)))
            {
                _follower = null; // Until the next slide is on the screen.
                advance = true;
            }
        }

        if (advance)
        {
            var run = _run;
            Dispatcher.UIThread.Post(() =>
            {
                if (IsOn && run == _run)
                {
                    Advance?.Invoke();
                }
            });
        }
    }

    private void OnProblem(string message, bool stopped)
    {
        if (IsOn && stopped)
        {
            Stop();
            Status = message;
        }
    }

    public void Dispose()
    {
        Stop();
        _microphone.Problem -= OnProblem;
    }
}

/// <summary>
/// The Vosk speech recogniser (https://alphacephei.com/vosk), which runs on this computer. Cantibeam does not come
/// with it: the user downloads the library for their system and a speech model for their language, and points
/// Cantibeam at the two folders. That keeps it optional, and Cantibeam's download small.
/// </summary>
public sealed class VoskWordRecognizer : IWordRecognizer
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr ModelNew(byte[] path);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Free(IntPtr handle);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr RecognizerNew(IntPtr model, float sampleRate, byte[] grammar);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int AcceptWaveform(IntPtr recognizer, short[] data, int length);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr Result(IntPtr recognizer);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SetLogLevel(int level);

    private readonly IntPtr _library;
    private readonly Free _modelFree;
    private readonly RecognizerNew _recognizerNew;
    private readonly Free _recognizerFree;
    private readonly AcceptWaveform _accept;
    private readonly Result _result;
    private readonly Result _partial;
    private IntPtr _model;
    private IntPtr _recognizer;

    /// <summary>The name of the Vosk library's file on a system.</summary>
    public static string LibraryFile(OSPlatform platform) =>
        platform == OSPlatform.Windows ? "libvosk.dll" : platform == OSPlatform.OSX ? "libvosk.dylib" : "libvosk.so";

    /// <summary>The Vosk library in a folder, or in the folder of that name inside it as the download unpacks; null when it is not there.</summary>
    public static string? FindLibrary(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            return null;
        }

        var name = LibraryFile(Core.Themes.CaptureDevice.CurrentPlatform);
        try
        {
            return Directory.EnumerateFiles(folder, name, new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true }).FirstOrDefault();
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>True for the folder of an unpacked Vosk model, or a folder that holds just that one.</summary>
    public static string? FindModel(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            return null;
        }

        static bool IsModel(string path) => Directory.Exists(Path.Combine(path, "am")) || File.Exists(Path.Combine(path, "final.mdl"));
        try
        {
            return IsModel(folder) ? folder : Directory.EnumerateDirectories(folder).FirstOrDefault(IsModel);
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>Opens the library and the model. Throws when either is missing or cannot be used.</summary>
    public VoskWordRecognizer(string libraryFolder, string modelFolder)
    {
        var file = FindLibrary(libraryFolder) ?? throw new DllNotFoundException(Loc.F("The folder holds no {0}.", LibraryFile(Core.Themes.CaptureDevice.CurrentPlatform)));
        var model = FindModel(modelFolder) ?? throw new IOException(Loc.T("The folder holds no Vosk speech model."));
        _library = NativeLibrary.Load(file); // By its full path, so the libraries it needs are found next to it.
        try
        {
            T Function<T>(string name)
                where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(_library, name));

            Function<SetLogLevel>("vosk_set_log_level")(-1);
            _modelFree = Function<Free>("vosk_model_free");
            _recognizerNew = Function<RecognizerNew>("vosk_recognizer_new_grm");
            _recognizerFree = Function<Free>("vosk_recognizer_free");
            _accept = Function<AcceptWaveform>("vosk_recognizer_accept_waveform_s");
            _result = Function<Result>("vosk_recognizer_result");
            _partial = Function<Result>("vosk_recognizer_partial_result");
            _model = Function<ModelNew>("vosk_model_new")(Utf8(model));
            if (_model == IntPtr.Zero)
            {
                throw new IOException(Loc.T("The Vosk speech model could not be opened."));
            }
        }
        catch
        {
            NativeLibrary.Free(_library);
            throw;
        }
    }

    public void Listen(IReadOnlyCollection<string> words)
    {
        ArgumentNullException.ThrowIfNull(words);
        if (_recognizer != IntPtr.Zero)
        {
            _recognizerFree(_recognizer);
            _recognizer = IntPtr.Zero;
        }

        // One phrase per word, and "[unk]" for everything else that is heard.
        var grammar = JsonSerializer.Serialize(words.Where(w => w.Length > 0).Append("[unk]").ToArray());
        _recognizer = _recognizerNew(_model, SpeechAudio.SampleRate, Utf8(grammar));
    }

    public (string Text, bool Ended) Hear(short[] samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (_recognizer == IntPtr.Zero || samples.Length == 0)
        {
            return (string.Empty, false);
        }

        var ended = _accept(_recognizer, samples, samples.Length) > 0;
        return (Text(Marshal.PtrToStringUTF8(ended ? _result(_recognizer) : _partial(_recognizer)), ended ? "text" : "partial"), ended);
    }

    /// <summary>The words in one of Vosk's answers, without the "[unk]" it writes for what it did not know.</summary>
    public static string Text(string? answer, string field)
    {
        if (string.IsNullOrEmpty(answer))
        {
            return string.Empty;
        }

        try
        {
            using var json = JsonDocument.Parse(answer);
            return json.RootElement.TryGetProperty(field, out var text) && text.ValueKind == JsonValueKind.String
                ? string.Join(' ', text.GetString()!.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w != "[unk]"))
                : string.Empty;
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }

    private static byte[] Utf8(string text) => [.. Encoding.UTF8.GetBytes(text), 0];

    public void Dispose()
    {
        if (_recognizer != IntPtr.Zero)
        {
            _recognizerFree(_recognizer);
            _recognizer = IntPtr.Zero;
        }

        if (_model != IntPtr.Zero)
        {
            _modelFree(_model);
            _model = IntPtr.Zero;
        }

        // The library stays loaded: Vosk keeps threads of its own, and unloading under them would bring the program down.
    }
}
