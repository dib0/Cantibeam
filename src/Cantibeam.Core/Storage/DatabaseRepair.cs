using System.Globalization;
using System.IO.Compression;
using Microsoft.Data.Sqlite;

namespace Cantibeam.Core.Storage;

/// <summary>What <see cref="DatabaseRepair"/> did with a song database that could not be opened.</summary>
/// <param name="DamagedCopy">Where the unreadable database was moved to.</param>
/// <param name="RestoredFrom">The backup whose song database was put back; null when none could be used.</param>
/// <param name="Error">Why the database could not be opened.</param>
public sealed record DatabaseRepairResult(string DamagedCopy, string? RestoredFrom, string Error)
{
    public string Message => RestoredFrom is null
        ? CoreText.F("The song library could not be opened ({0}) and no backup could replace it, so Cantibeam started with an empty library. The damaged file is kept as {1}.", Error, Path.GetFileName(DamagedCopy))
        : CoreText.F("The song library could not be opened ({0}). The songs from the backup {1} were put back; changes made since then are not in it. The damaged file is kept as {2}.", Error, Path.GetFileName(RestoredFrom), Path.GetFileName(DamagedCopy));
}

/// <summary>
/// Gets the app going when its song database is damaged: the damaged file is moved aside (never deleted) and the song
/// database of the newest backup that still opens is put in its place. Only the song database: Bibles, media and
/// settings are left as they are.
/// </summary>
public static class DatabaseRepair
{
    /// <summary>How many backups are tried, newest first, before starting with an empty library.</summary>
    public const int MaxBackupsTried = 5;

    private const string DatabaseEntry = "cantibeam.db";

    public static async Task<DatabaseRepairResult> RepairAsync(AppPaths paths, IEnumerable<string> backupFolders, string error, DateTime now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(backupFolders);
        SqliteConnection.ClearAllPools();

        var suffix = ".damaged-" + now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var damaged = paths.DatabaseFile + suffix;
        foreach (var part in new[] { string.Empty, "-wal", "-shm" })
        {
            if (File.Exists(paths.DatabaseFile + part))
            {
                File.Move(paths.DatabaseFile + part, paths.DatabaseFile + suffix + part, overwrite: true);
            }
        }

        foreach (var backup in AutomaticBackup.List([.. backupFolders]).Take(MaxBackupsTried))
        {
            if (await TryPutBackAsync(backup.Path, paths.DatabaseFile, cancellationToken).ConfigureAwait(false))
            {
                return new DatabaseRepairResult(damaged, backup.Path, error);
            }
        }

        return new DatabaseRepairResult(damaged, null, error);
    }

    // Puts the song database of the backup in place when it is there and opens; false (and nothing changed) otherwise.
    private static async Task<bool> TryPutBackAsync(string zipFile, string databaseFile, CancellationToken cancellationToken)
    {
        var temp = databaseFile + ".repair";
        try
        {
            using (var zip = await ZipFile.OpenReadAsync(zipFile, cancellationToken).ConfigureAwait(false))
            {
                if (zip.GetEntry(DatabaseEntry) is not { } entry)
                {
                    return false;
                }

                await Security.SafeArchive.ExtractEntryAsync(entry, temp, Security.ArchiveLimits.Default with { MaxTotalBytes = long.MaxValue }, cancellationToken).ConfigureAwait(false);
            }

            using (var repository = new SongRepository(temp))
            {
                await repository.InitialiseAsync(cancellationToken).ConfigureAwait(false);
                await repository.CountAsync(cancellationToken).ConfigureAwait(false);
            }

            SqliteConnection.ClearAllPools();
            File.Move(temp, databaseFile, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or SqliteException)
        {
            SqliteConnection.ClearAllPools();
            TryDelete(temp);
            TryDelete(temp + "-wal");
            TryDelete(temp + "-shm");
            return false;
        }
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left behind; the next repair overwrites it.
        }
    }
}
