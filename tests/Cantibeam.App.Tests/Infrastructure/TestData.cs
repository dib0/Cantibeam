using Cantibeam.App.Services;
using Cantibeam.Core.Songs;
using Cantibeam.Core.Storage;

namespace Cantibeam.App.Tests;

/// <summary>A data folder in the temp directory with started <see cref="AppServices"/>; never the user's own data.</summary>
internal sealed class TestData : IDisposable
{
    private TestData(string root, AppServices services)
    {
        Root = root;
        Services = services;
    }

    public string Root { get; }

    public AppServices Services { get; }

    public AppPaths Paths => Services.Paths;

    /// <summary>Starts the services on a new temporary folder. Call on the UI thread (themes load there).</summary>
    public static async Task<TestData> CreateAsync()
    {
        var root = Directory.CreateTempSubdirectory("cantibeam-app-").FullName;
        var services = await AppServices.StartAsync(new AppPaths(root), TestContext.Current.CancellationToken);

        // Bas's machine may have Quelea installed: never offer its import in a test.
        services.Settings.QueleaImportOffered = true;

        // No backup at every start of a test; the tests of backups turn it on.
        services.Settings.AutoBackup = false;

        // Schedules from the portal go into the temporary folder, never into Documents.
        services.Settings.PortalDownloadFolder = Path.Combine(root, "portal-downloads");
        return new TestData(root, services);
    }

    /// <summary>A path for a new file in the data folder's scratch area.</summary>
    public string File(string name)
    {
        var dir = Path.Combine(Root, "scratch");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, name);
    }

    public async Task<Song> AddSongAsync(string title, string lyrics = "Verse 1\nFirst line\nSecond line\n\nChorus\nChorus line", string author = "")
    {
        var song = new Song { Title = title, Author = author, Lyrics = lyrics };
        await Services.Songs.SaveAsync(song, TestContext.Current.CancellationToken);
        return song;
    }

    public void Dispose()
    {
        Services.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Directory.Delete(Root, recursive: true);
                return;
            }
            catch (IOException)
            {
                Thread.Sleep(100);
            }
            catch (UnauthorizedAccessException)
            {
                Thread.Sleep(100);
            }
        }
    }
}
