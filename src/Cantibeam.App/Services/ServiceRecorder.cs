using System.Runtime.InteropServices;
using Cantibeam.Core.Themes;
using LibVLCSharp.Shared;

namespace Cantibeam.App.Services;

/// <summary>Records sound to a file.</summary>
public interface IServiceRecorder : IDisposable
{
    /// <summary>Starts recording <paramref name="device"/> (empty for the default one) to an MP3 file.</summary>
    void Start(string device, string file);

    /// <summary>Ends the recording and finishes the file.</summary>
    Task StopAsync();

    /// <summary>The input stopped by itself or could not be opened; raised on another thread.</summary>
    event Action? Failed;
}

/// <summary>
/// Records the sound of a microphone or sound card input as MP3, through VLC. An MP3 is written as it goes, so what was
/// recorded can still be played when the computer stops halfway.
/// </summary>
public sealed class VlcServiceRecorder : IServiceRecorder
{
    private readonly Func<string, (string Location, IReadOnlyList<string> Options)> _open;
    private LibVLC? _libVlc;
    private MediaPlayer? _player;

    /// <param name="open">The VLC address of a device; tests give a file. Null opens the system's devices.</param>
    public VlcServiceRecorder(Func<string, (string Location, IReadOnlyList<string> Options)>? open = null) =>
        _open = open ?? (device => Open(device, CaptureDevice.CurrentPlatform));

    public event Action? Failed;

    /// <summary>The VLC address and options that open a sound input; only Windows can choose one by name.</summary>
    public static (string Location, IReadOnlyList<string> Options) Open(string device, OSPlatform platform) =>
        device.Length > 0 && platform == OSPlatform.Windows
            ? ("dshow://", [":dshow-vdev=none", ":dshow-adev=" + device, ":live-caching=300"])
            : VlcAudioCapture.Open(platform);

    /// <summary>The VLC output chain that writes an MP3 to <paramref name="file"/>.</summary>
    public static string Output(string file)
    {
        ArgumentNullException.ThrowIfNull(file);
        var path = (Path.DirectorySeparatorChar == '\\' ? file.Replace('\\', '/') : file.Replace("\\", "\\\\", StringComparison.Ordinal)).Replace("'", "\\'", StringComparison.Ordinal);
        return $":sout=#transcode{{vcodec=none,acodec=mp3,ab=128,channels=2,samplerate=44100}}:std{{access=file,mux=raw,dst='{path}'}}";
    }

    public void Start(string device, string file)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (_player is not null)
        {
            throw new InvalidOperationException("Already recording.");
        }

        VlcLibrary.Initialize();
        _libVlc ??= new LibVLC("--quiet");
        var (location, options) = _open(device);
        using var media = new Media(_libVlc, location, FromType.FromLocation);
        foreach (var option in options)
        {
            media.AddOption(option);
        }

        media.AddOption(Output(file));
        var player = new MediaPlayer(_libVlc) { Media = media };
        player.EncounteredError += OnStopped;
        player.EndReached += OnStopped;
        if (!player.Play())
        {
            player.Dispose();
            throw new InvalidOperationException(Loc.T("VLC could not start recording."));
        }

        _player = player;
    }

    // On VLC's own thread: nothing may be asked of the player here.
    private void OnStopped(object? sender, EventArgs e) => Failed?.Invoke();

    public Task StopAsync()
    {
        if (_player is not { } player)
        {
            return Task.CompletedTask;
        }

        _player = null;
        player.EncounteredError -= OnStopped;
        player.EndReached -= OnStopped;
        return Task.Run(() =>
        {
            player.Stop();
            player.Dispose();
        });
    }

    public void Dispose()
    {
        // The last seconds are still being written: a moment for that, but never a program that does not close.
        if (StopAsync().Wait(TimeSpan.FromSeconds(5)))
        {
            _libVlc?.Dispose();
        }

        _libVlc = null;
    }
}
