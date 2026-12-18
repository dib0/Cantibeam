namespace Cantibeam.App.Services;

/// <summary>
/// Looks whether a file is there without holding up the screen: a file on a network share that is gone can take
/// the system half a minute to answer, which on the UI thread would freeze the projector at the moment of going live.
/// </summary>
public static class FileProbe
{
    /// <summary>How long the UI thread waits for an answer; local files answer well within it.</summary>
    public static readonly TimeSpan Wait = TimeSpan.FromMilliseconds(250);

    /// <summary>Whether the file is there; null when the answer did not come in time.</summary>
    public static bool? Exists(string path, TimeSpan? wait = null)
    {
        var probe = Task.Run(() => File.Exists(path));
        return probe.Wait(wait ?? Wait) ? probe.Result : null;
    }
}
