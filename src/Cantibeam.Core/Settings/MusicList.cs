namespace Cantibeam.Core.Settings;

/// <summary>Music files under a name, to play on while the slides change (before and after the service).</summary>
public sealed class MusicList
{
    public string Name { get; set; } = string.Empty;

    public List<string> Files { get; set; } = [];
}
