using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia;

namespace Cantibeam.App.Services;

/// <summary>
/// Where the main window was when Cantibeam closed, so it opens there again. Kept in a file of its own instead of the
/// settings: it is needed before the settings are read, and belongs to this computer, so backups leave it out.
/// </summary>
/// <param name="X">The place of the window in screen pixels, when it is not maximised.</param>
/// <param name="Y">See <paramref name="X"/>.</param>
/// <param name="Width">The size in layout units, when it is not maximised.</param>
/// <param name="Height">See <paramref name="Width"/>.</param>
/// <param name="Maximised">Whether the window was maximised.</param>
/// <param name="Screen">The screen it was on (<see cref="Core.Settings.ScreenInfo.Key"/>): in another building the projector can be at the same place.</param>
public sealed record WindowPlacement(int X, int Y, double Width, double Height, bool Maximised, string? Screen = null)
{
    // So much of the title bar must be on a screen to take hold of the window with the mouse.
    private const int Grip = 100;
    private const int TitleBar = 30;

    /// <summary>Reads the file; null when there is none or it cannot be used.</summary>
    public static WindowPlacement? Load(string path)
    {
        try
        {
            return File.Exists(path) && JsonSerializer.Deserialize(File.ReadAllText(path), WindowPlacementJson.Default.WindowPlacement) is { Width: > 0, Height: > 0 } placement
                ? placement
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public void Save(string path)
    {
        try
        {
            File.WriteAllText(path, JsonSerializer.Serialize(this, WindowPlacementJson.Default.WindowPlacement));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The window opens at its usual size next time.
        }
    }

    /// <summary>
    /// The usable area of the screen the window can be taken hold of on, among <paramref name="areas"/>; null when that
    /// screen is gone, such as a second screen that is not connected now.
    /// </summary>
    public int? ScreenAmong(IReadOnlyList<(PixelRect Area, double Scaling)> areas)
    {
        ArgumentNullException.ThrowIfNull(areas);
        var best = areas
            .Select((a, i) => (Index: i, On: a.Area.Intersect(new PixelRect(X, Y, (int)(Width * a.Scaling), (int)(TitleBar * a.Scaling)))))
            .Where(s => s.On.Width >= Grip && s.On.Height > 0)
            .OrderByDescending(s => s.On.Width)
            .Select(s => (int?)s.Index)
            .FirstOrDefault();
        return best;
    }
}

[JsonSerializable(typeof(WindowPlacement))]
internal sealed partial class WindowPlacementJson : JsonSerializerContext;
