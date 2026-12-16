namespace Cantibeam.App.Services;

/// <summary>
/// Finds libVLC: next to the program on Windows, the system's on Linux, and inside VLC.app on macOS (VLC from
/// videolan.org, in Applications or the user's own Applications folder).
/// </summary>
public static class VlcLibrary
{
    /// <summary>Loads libVLC; throws as LibVLCSharp does when it is not there.</summary>
    public static void Initialize()
    {
        if (OperatingSystem.IsMacOS() && MacFolder(MacApps()) is { } app)
        {
            Environment.SetEnvironmentVariable("VLC_PLUGIN_PATH", Path.Combine(app, "plugins"));
            LibVLCSharp.Shared.Core.Initialize(Path.Combine(app, "lib"));
            return;
        }

        LibVLCSharp.Shared.Core.Initialize();
    }

    /// <summary>The Contents/MacOS folder of the first VLC.app that has libVLC, or null.</summary>
    public static string? MacFolder(IEnumerable<string> apps) =>
        apps.Select(app => Path.Combine(app, "Contents", "MacOS"))
            .FirstOrDefault(folder => File.Exists(Path.Combine(folder, "lib", "libvlc.dylib")));

    private static IEnumerable<string> MacApps()
    {
        yield return "/Applications/VLC.app";
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Applications", "VLC.app");
    }
}
