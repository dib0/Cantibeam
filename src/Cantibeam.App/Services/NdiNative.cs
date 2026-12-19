using System.Runtime.InteropServices;

namespace Cantibeam.App.Services;

/// <summary>
/// The few NDI functions Cantibeam needs, bound at run time to the NDI runtime that NDI Tools or
/// the NDI Runtime installer puts on the computer. Nothing of NDI is shipped with Cantibeam.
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

    private static readonly Lock Gate = new();
    private static bool _attempted;
    private static string? _loadError;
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
        var handle = Candidates().Select(path => NativeLibrary.TryLoad(path, out var h) ? h : 0).FirstOrDefault(h => h != 0);
        if (handle == 0)
        {
            return Loc.T("The NDI runtime was not found. Install NDI Tools or the NDI Runtime from ndi.video, then restart Cantibeam.");
        }

        try
        {
            _initialize = (delegate* unmanaged[Cdecl]<byte>)NativeLibrary.GetExport(handle, "NDIlib_initialize");
            _sendCreate = (delegate* unmanaged[Cdecl]<SendCreate*, nint>)NativeLibrary.GetExport(handle, "NDIlib_send_create");
            _sendDestroy = (delegate* unmanaged[Cdecl]<nint, void>)NativeLibrary.GetExport(handle, "NDIlib_send_destroy");
            _sendVideoAsync = (delegate* unmanaged[Cdecl]<nint, VideoFrame*, void>)NativeLibrary.GetExport(handle, "NDIlib_send_send_video_async_v2");
        }
        catch (EntryPointNotFoundException)
        {
            return Loc.T("The installed NDI runtime is too old. Install the current NDI Runtime from ndi.video.");
        }

        return _initialize() != 0 ? null : Loc.T("NDI could not start: this processor is not supported.");
    }

    private static IEnumerable<string> Candidates()
    {
        if (OperatingSystem.IsWindows())
        {
            foreach (var variable in new[] { "NDI_RUNTIME_DIR_V6", "NDI_RUNTIME_DIR_V5" })
            {
                if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } dir)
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
            yield return "libndi.so.6";
            yield return "libndi.so.5";
            yield return "libndi.so";
        }
    }
}
