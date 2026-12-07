using Cantibeam.Core.Bible;
using Cantibeam.Core.Settings;
using Cantibeam.Core.Storage;
using Cantibeam.Core.Themes;

namespace Cantibeam.Mcp;

/// <summary>
/// What the MCP tools work with: the program's own song library, Bibles and settings, so a song an
/// assistant adds shows up in the program straight away.
/// </summary>
/// <param name="bibles">The loaded Bibles; may wait for the program to finish loading them.</param>
/// <param name="settings">The current settings (read only, for the default Bible and slide options).</param>
public sealed class CantibeamLibrary(AppPaths paths, SongRepository songs, Func<Task<BibleLibrary>> bibles, Func<AppSettings> settings)
{
    public AppPaths Paths { get; } = paths;

    public SongRepository Songs { get; } = songs;

    public Task<BibleLibrary> GetBiblesAsync() => bibles();

    public AppSettings Settings => settings();

    public Task<IReadOnlyList<Theme>> GetThemesAsync(CancellationToken cancellationToken = default) => Songs.GetThemesAsync(cancellationToken);
}
