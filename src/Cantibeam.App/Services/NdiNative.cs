using System.Runtime.InteropServices;

namespace Cantibeam.App.Services;

/// <summary>
/// The few NDI functions Cantibeam needs, bound at run time to the NDI runtime that NDI Tools or
/// the NDI Runtime installer puts on the computer. Nothing of NDI is shipped with Cantibeam. Any version from
/// NDI 2 will do; the newest one found is used.
/// </summary>
internal static unsafe class NdiNative
{
    /// <summary>Four-character code for 8-bit blue, green, red and an ignored fourth byte.</summary>
    public const int FourCcBgrx = 'B' | ('G' << 8) | ('R' << 16) | ('X' << 24);

    /// <summary>Four-character code for 8-bit red, green, blue and an ignored fourth byte.</summary>
    public const int FourCcRgbx = 'R' | ('G' << 8) | ('B' << 16) | ('X' << 24);

    /// <summary>As <see cref="FourCcBgrx"/>, with the fourth byte the opacity.</summary>
    public const int FourCcBgra = 'B' | ('G' << 8) | ('R' << 16) | ('A' << 24);

    /// <summary>As <see cref="FourCcRgbx"/>, with the fourth byte the opacity.</summary>
    public const int FourCcRgba = 'R' | ('G' << 8) | ('B' << 16) | ('A' << 24);

    private const int NewestVersion = 6;
    private const int OldestVersion = 2;

    private static readonly Lock Gate = new();
    private static bool _attempted;
    private static string? _loadError;

    /// <summary>
    /// NDI 2 is in use: it has only the first video function, whose frame lacks the last two fields of
    /// <see cref="VideoFrame"/> (and so ignores them), and it knows BGRA but not the other pixel formats used here.
    /// </summary>
    public static bool IsFirstGeneration { get; private set; }

    private static delegate* unmanaged[Cdecl]<byte> _initialize;
    private static delegate* unmanaged[Cdecl]<SendCreate*, nint> _sendCreate;
    private static delegate* unmanaged[Cdecl]<nint, void> _sendDestroy;
    private static delegate* unmanaged[Cdecl]<nint, VideoFrame*, void> _sendVideoAsync;

    [StructLayout(LayoutKind.Sequential)]
    public struct SendCreate
    {
        public nint Name;
        public nint Groups;
        public byte ClockVideo;
        public byte ClockAudio;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct VideoFrame
    {
        public int XRes;
        public int YRes;
        public int FourCc;
        public int FrameRateN;
        public int FrameRateD;
        public float PictureAspectRatio;
        public int FrameFormat;
        public long Timecode;
        public nint Data;
        public int LineStride;
        public nint Metadata;
        public long Timestamp;
    }

    /// <summary>Loads and initialises the NDI runtime once. Returns null when it is ready, otherwise why not.</summary>
    public static string? Load()
    {
        lock (Gate)
        {
            if (_attempted)
            {
                return _loadError;
            }

            _attempted = true;
            _loadError = TryLoad();
            return _loadError;
        }
    }

    // Not covered: calls into the NDI runtime, which tests and CI do not have.
    [System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
    public static nint CreateSender(string name)
    {
        var utf8 = Marshal.StringToCoTaskMemUTF8(name);
        try
        {
            var create = new SendCreate { Name = utf8, ClockVideo = 0, ClockAudio = 0 };
            return _sendCreate(&create);
        }
        finally
        {
            Marshal.FreeCoTaskMem(utf8);
        }
    }

    /// <summary>
    /// Sends a frame without waiting. NDI keeps reading the buffer until the next call, so the
    /// caller alternates between two buffers; a null frame waits until NDI is done with the last one.
    /// </summary>
    // Not covered: calls into the NDI runtime, which tests and CI do not have.
    [System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
    public static void SendVideoAsync(nint sender, VideoFrame* frame) => _sendVideoAsync(sender, frame);

    // Not covered: calls into the NDI runtime, which tests and CI do not have.
    [System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
    public static void DestroySender(nint sender)
    {
        _sendVideoAsync(sender, null);
        _sendDestroy(sender);
    }

    private static string? TryLoad()
    {
        var handle = Candidates(InstalledVariable).Select(path => NativeLibrary.TryLoad(path, out var h) ? h : 0).FirstOrDefault(h => h != 0);
        if (handle == 0)
        {
            return Loc.T("The NDI runtime was not found. Install NDI Tools or the NDI Runtime from ndi.video, then restart Cantibeam.");
        }

        try
        {
            _initialize = (delegate* unmanaged[Cdecl]<byte>)NativeLibrary.GetExport(handle, "NDIlib_initialize");
            _sendCreate = (delegate* unmanaged[Cdecl]<SendCreate*, nint>)NativeLibrary.GetExport(handle, "NDIlib_send_create");
            _sendDestroy = (delegate* unmanaged[Cdecl]<nint, void>)NativeLibrary.GetExport(handle, "NDIlib_send_destroy");
            if (!NativeLibrary.TryGetExport(handle, "NDIlib_send_send_video_async_v2", out var send))
            {
                send = NativeLibrary.GetExport(handle, "NDIlib_send_send_video_async");
                IsFirstGeneration = true;
            }

            _sendVideoAsync = (delegate* unmanaged[Cdecl]<nint, VideoFrame*, void>)send;
        }
        catch (EntryPointNotFoundException)
        {
            return Loc.T("The installed NDI runtime is too old. Install the current NDI Runtime from ndi.video.");
        }

        return _initialize() != 0 ? null : Loc.T("NDI could not start: this processor is not supported.");
    }

    /// <summary>
    /// A variable from Cantibeam's own environment, or else from the computer's settings: a program started by
    /// one that was already open when NDI was installed does not get the new variables.
    /// </summary>
    internal static string? InstalledVariable(string name) => InstalledVariable(name, Environment.GetEnvironmentVariable);

    internal static string? InstalledVariable(string name, Func<string, EnvironmentVariableTarget, string?> read) =>
        new[] { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine }
            .Select(target => read(name, target))
            .FirstOrDefault(value => !string.IsNullOrEmpty(value));

    /// <summary>Where the NDI library can be, the newest version first. Each version's installer sets a variable of its own.</summary>
    internal static IEnumerable<string> Candidates(Func<string, string?> variable)
    {
        if (OperatingSystem.IsWindows())
        {
            for (var version = NewestVersion; version >= OldestVersion; version--)
            {
                if (variable($"NDI_RUNTIME_DIR_V{version}") is { Length: > 0 } dir)
                {
                    yield return Path.Combine(dir, "Processing.NDI.Lib.x64.dll");
                }
            }

            yield return "Processing.NDI.Lib.x64.dll";
        }
        else if (OperatingSystem.IsMacOS())
        {
            // The NDI SDK for Apple and NDI Tools put the library here.
            yield return "/Library/NDI SDK for Apple/lib/macOS/libndi.dylib";
            yield return "/usr/local/lib/libndi.dylib";
            yield return "libndi.dylib";
        }
        else
        {
            for (var version = NewestVersion; version >= OldestVersion; version--)
            {
                yield return $"libndi.so.{version}";
            }

            yield return "libndi.so";
        }
    }
}
