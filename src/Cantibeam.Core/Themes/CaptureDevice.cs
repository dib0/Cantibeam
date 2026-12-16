using System.Runtime.InteropServices;

namespace Cantibeam.Core.Themes;

/// <summary>
/// A camera or capture card as a background: how it is named in the background player, and how VLC opens it on
/// each system (DirectShow on Windows, Video4Linux on Linux, AVFoundation on macOS).
/// </summary>
public static class CaptureDevice
{
    /// <summary>Marks a camera in the background player's source, where files have their path.</summary>
    public const string Prefix = "capture:";

    /// <summary>The player source for a device; an empty name is the system's default camera.</summary>
    public static string Source(string? device) => Prefix + (device ?? string.Empty).Trim();

    /// <summary>The device in a player source, or null when the source is a file.</summary>
    public static string? FromSource(string? source) =>
        source is not null && source.StartsWith(Prefix, StringComparison.Ordinal) ? source[Prefix.Length..] : null;

    /// <summary>The VLC address and options that open a device on the given system.</summary>
    public static (string Location, IReadOnlyList<string> Options) Open(string device, OSPlatform platform)
    {
        device = device.Trim();
        if (platform == OSPlatform.Windows)
        {
            List<string> options = [":dshow-adev=none", ":live-caching=100"];
            if (device.Length > 0)
            {
                options.Insert(0, ":dshow-vdev=" + device);
            }

            return ("dshow://", options);
        }

        if (platform == OSPlatform.OSX)
        {
            return ("avcapture://" + device, [":live-caching=100"]);
        }

        return ("v4l2://" + (device.Length > 0 ? device : "/dev/video0"), [":live-caching=100"]);
    }

    /// <summary>The system this runs on, for <see cref="Open"/>.</summary>
    public static OSPlatform CurrentPlatform =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? OSPlatform.Windows
        : RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? OSPlatform.OSX
        : OSPlatform.Linux;
}
