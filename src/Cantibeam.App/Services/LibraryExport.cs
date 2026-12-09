using System.Text;
using Cantibeam.Core.Songs;
using Cantibeam.Core.Storage;

namespace Cantibeam.App.Services;

/// <summary>File > Back up library and Library > Export songs: copies of the library to keep or to take elsewhere.</summary>
public sealed class LibraryExport(AppServices services, IDialogService dialogs)
{
    /// <summary>Asks where to save, then writes the backup zip; returns what to say in the status bar, or null when cancelled.</summary>
    public async Task<string?> BackUpAsync()
    {
        var title = Loc.T("Back up library");
        if (await dialogs.SaveFileAsync(title, LibraryBackup.SuggestedName(DateTime.Today), new FileFilter(Loc.T("Zip file"), "*.zip")) is not { } file)
        {
            return null;
        }

        try
        {
            var files = await dialogs.RunWithProgressAsync(title, Loc.T("Copying the song library"), async (step, token) =>
                (object)await LibraryBackup.CreateAsync(services.Paths, file, new Progress<string>(step), token));
            return files is int count ? Loc.F("Backed up {0} files to {1}.", count, file) : Loc.T("The backup was stopped.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            await dialogs.ShowMessageAsync(title, Loc.F("The backup could not be made: {0}", ex.Message));
            return null;
        }
    }

    /// <summary>Asks for a folder, then writes every song of the library to it, one file per song.</summary>
    public async Task<string?> ExportSongsAsync(SongExportFormat format)
    {
        var title = format == SongExportFormat.OpenLyrics ? Loc.T("Export songs as OpenLyrics") : Loc.T("Export songs as ChordPro");
        if (await dialogs.PickFolderAsync(title) is not { } folder)
        {
            return null;
        }

        try
        {
            var written = await dialogs.RunWithProgressAsync(title, Loc.T("Reading the songs"), async (step, token) =>
                (object)await WriteAsync(folder, format, step, token));
            return written is int count ? Loc.F("Exported {0} songs to {1}.", count, folder) : Loc.T("The export was stopped.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await dialogs.ShowMessageAsync(title, Loc.F("The songs could not be exported: {0}", ex.Message));
            return null;
        }
    }

    private async Task<int> WriteAsync(string folder, SongExportFormat format, Action<string> step, CancellationToken token)
    {
        Directory.CreateDirectory(folder);
        var summaries = await services.Songs.GetAllSummariesAsync(token);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var count = 0;
        foreach (var summary in summaries)
        {
            token.ThrowIfCancellationRequested();
            if (await services.Songs.GetAsync(summary.Id, token) is not { } song)
            {
                continue;
            }

            var extension = format == SongExportFormat.OpenLyrics ? ".xml" : ".cho";
            var name = SongExport.FileName(song, extension);
            for (var n = 2; !used.Add(name) || File.Exists(Path.Combine(folder, name)); n++)
            {
                name = Path.GetFileNameWithoutExtension(SongExport.FileName(song, extension)) + $" ({n})" + extension;
            }

            var path = Path.Combine(folder, name);
            if (format == SongExportFormat.OpenLyrics)
            {
                await using var stream = File.Create(path);
                await SongExport.ToOpenLyrics(song).SaveAsync(stream, System.Xml.Linq.SaveOptions.None, token);
            }
            else
            {
                await File.WriteAllTextAsync(path, SongExport.ToChordPro(song), new UTF8Encoding(false), token);
            }

            if (++count % 50 == 0)
            {
                step(Loc.F("Exported {0} of {1} songs", count, summaries.Count));
            }
        }

        return count;
    }
}
