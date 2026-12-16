using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Cantibeam.App.Services;

/// <summary>
/// The cameras and capture cards this computer has, for a camera background. Windows lists DirectShow video
/// devices from the registry and Linux lists /dev/video*; macOS uses the default camera.
/// </summary>
public static class CaptureDevices
{
    // DirectShow's video input device category.
    private const string VideoInputCategory = @"SOFTWARE\Classes\CLSID\{860BB310-5D01-11d0-BD3B-00A0C911CE86}\Instance";

    /// <summary>The device names, sorted; the default camera ("") is not in the list.</summary>
    public static IReadOnlyList<string> List()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                return Windows();
            }

            return OperatingSystem.IsLinux() ? Linux("/dev") : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return [];
        }
    }

    /// <summary>The video devices in a /dev folder.</summary>
    public static IReadOnlyList<string> Linux(string dev) =>
        Directory.Exists(dev) ? [.. Directory.GetFiles(dev, "video*").Order(StringComparer.Ordinal)] : [];

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<string> Windows()
    {
        using var key = Registry.LocalMachine.OpenSubKey(VideoInputCategory);
        if (key is null)
        {
            return [];
        }

        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in key.GetSubKeyNames())
        {
            using var device = key.OpenSubKey(id);
            if (device?.GetValue("FriendlyName") is string { Length: > 0 } name)
            {
                names.Add(name);
            }
        }

        return [.. names];
    }
}
