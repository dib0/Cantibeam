using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cantibeam.Core.Security;
using Microsoft.Data.Sqlite;

namespace Cantibeam.Core.Storage;

/// <summary>What a restore did, for the message shown after the start.</summary>
public sealed record RestoreResult(bool Succeeded, string Message);

/// <summary>
/// Puts a backup made by <see cref="LibraryBackup"/> back as the data folder. The song database cannot be swapped
/// while it is open, so the restore is planned (<see cref="Plan"/>), Cantibeam starts again, and the restore is done
/// at the start before the database is opened (<see cref="ApplyPendingAsync"/>).
/// <para>
/// Nothing is lost: what is there is first saved as a backup "before restore", the backup is unpacked into a
/// folder of its own, and only when all of it is there are the files swapped in. AI keys and the assistant token,
/// which backups never hold, are kept from the current settings.
/// </para>
/// </summary>
public static class LibraryRestore
{
    private const string PendingName = "restore-pending.json";
    private const string StagingName = "restore-staging";
    private const string PreviousName = "restore-previous";

    // What a backup may put back; anything else in the zip is left out.
    private static readonly string[] Folders = ["bibles", "media", "embedded", "schedules"];

    private static readonly string[] SecretSettings = ["AiApiKeys", "McpToken", "StandbyToken"];

    private static string PendingFile(AppPaths paths) => Path.Combine(paths.Root, PendingName);

    /// <summary>Whether a restore waits for the next start.</summary>
    public static bool IsPending(AppPaths paths) => File.Exists(PendingFile(paths));

    /// <summary>Plans the restore of <paramref name="zipFile"/> for the next start; throws <see cref="InvalidDataException"/> when it is no Cantibeam backup.</summary>
    public static void Plan(AppPaths paths, string zipFile)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentException.ThrowIfNullOrWhiteSpace(zipFile);
        var full = Path.GetFullPath(zipFile);
        if (!LibraryBackup.IsBackup(full))
        {
            throw new InvalidDataException(CoreText.F("{0} is not a Cantibeam backup.", Path.GetFileName(full)));
        }

        Directory.CreateDirectory(paths.Root);
        File.WriteAllText(PendingFile(paths), new JsonObject { ["zip"] = full }.ToJsonString());
    }

    /// <summary>Drops a planned restore.</summary>
    public static void Cancel(AppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        File.Delete(PendingFile(paths));
    }

    /// <summary>Does a planned restore, before anything in the data folder is opened. Returns null when none was planned.</summary>
    public static async Task<RestoreResult?> ApplyPendingAsync(AppPaths paths, DateTime now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var pending = PendingFile(paths);
        if (!File.Exists(pending))
        {
            return null;
        }

        string? zip = null;
        try
        {
            zip = JsonNode.Parse(await File.ReadAllTextAsync(pending, cancellationToken).ConfigureAwait(false))?["zip"]?.GetValue<string>();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
        }

        // Done once only, also when it fails: a broken backup must not stop every start.
        File.Delete(pending);
        if (string.IsNullOrWhiteSpace(zip) || !File.Exists(zip))
        {
            return new RestoreResult(false, CoreText.T("The backup to restore was not found. Nothing was changed."));
        }

        try
        {
            var before = await RestoreAsync(paths, zip, now, cancellationToken).ConfigureAwait(false);
            return new RestoreResult(true, before is null
                ? CoreText.F("{0} was restored.", Path.GetFileName(zip))
                : CoreText.F("{0} was restored. What was there before is kept in {1}.", Path.GetFileName(zip), before));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or SqliteException or JsonException)
        {
            return new RestoreResult(false, CoreText.F("The backup could not be restored, nothing was changed: {0}", ex.Message));
        }
    }

    /// <summary>
    /// Restores <paramref name="zipFile"/> into the data folder, which must not be in use. Returns the backup made of
    /// what was there before, or null when there was nothing to keep.
    /// </summary>
    public static async Task<string?> RestoreAsync(AppPaths paths, string zipFile, DateTime now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (!LibraryBackup.IsBackup(zipFile))
        {
            throw new InvalidDataException(CoreText.F("{0} is not a Cantibeam backup.", Path.GetFileName(zipFile)));
        }

        SqliteConnection.ClearAllPools();
        var staging = Path.Combine(paths.Root, StagingName);
        var previous = Path.Combine(paths.Root, PreviousName);
        DeleteFolder(staging);
        DeleteFolder(previous);

        try
        {
            // 1. Unpack into a folder of its own; a damaged zip stops here with nothing changed.
            await UnpackAsync(zipFile, staging, cancellationToken).ConfigureAwait(false);
            var restoredSettings = Path.Combine(staging, Path.GetFileName(paths.SettingsFile));
            if (File.Exists(restoredSettings) && File.Exists(paths.SettingsFile))
            {
                await File.WriteAllBytesAsync(restoredSettings, KeepSecrets(await File.ReadAllBytesAsync(restoredSettings, cancellationToken).ConfigureAwait(false), await File.ReadAllBytesAsync(paths.SettingsFile, cancellationToken).ConfigureAwait(false)), cancellationToken).ConfigureAwait(false);
            }

            // 2. Keep what is there now as a backup of its own.
            string? before = null;
            if (File.Exists(paths.DatabaseFile) || AutomaticBackup.HasFiles(paths))
            {
                before = Path.Combine(paths.BackupsDirectory, AutomaticBackup.BeforeRestoreName(now));
                Directory.CreateDirectory(paths.BackupsDirectory);
                await LibraryBackup.CreateAsync(paths, before, cancellationToken: cancellationToken).ConfigureAwait(false);
                SqliteConnection.ClearAllPools();
            }

            // 3. Swap: move the current files aside, the restored ones in; on any failure put the current ones back.
            var database = Path.GetFileName(paths.DatabaseFile);
            List<string> replaced = [database, database + "-wal", database + "-shm", .. Folders];
            if (File.Exists(restoredSettings))
            {
                replaced.Add(Path.GetFileName(paths.SettingsFile));
            }

            // What the portal sync saw belongs to the library being replaced. Kept, it would make the next sync take
            // everything added since the backup for deleted here and delete it on the portal and every other device.
            // It is moved aside (never in), so the next sync compares everything afresh.
            replaced.Add(Path.GetFileName(paths.PortalSyncStateFile));

            Directory.CreateDirectory(previous);
            var movedAside = new List<string>();
            var movedIn = new List<string>();
            try
            {
                foreach (var name in replaced)
                {
                    if (Move(Path.Combine(paths.Root, name), Path.Combine(previous, name)))
                    {
                        movedAside.Add(name);
                    }
                }

                foreach (var name in replaced)
                {
                    if (Move(Path.Combine(staging, name), Path.Combine(paths.Root, name)))
                    {
                        movedIn.Add(name);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                foreach (var name in movedIn)
                {
                    TryMove(Path.Combine(paths.Root, name), Path.Combine(staging, name));
                }

                foreach (var name in movedAside)
                {
                    TryMove(Path.Combine(previous, name), Path.Combine(paths.Root, name));
                }

                if (!Directory.EnumerateFileSystemEntries(previous).Any())
                {
                    Directory.Delete(previous);
                }

                throw;
            }

            DeleteFolder(previous);
            return before;
        }
        finally
        {
            // Unpacked files that were not swapped in (after a failure) are not needed.
            TryDeleteFolder(staging);
        }
    }

    private static async Task UnpackAsync(string zipFile, string staging, CancellationToken cancellationToken)
    {
        var limits = ArchiveLimits.Default;
        using var zip = await ZipFile.OpenReadAsync(zipFile, cancellationToken).ConfigureAwait(false);

        var wanted = zip.Entries.Where(e => IsRestored(e.FullName) && !e.FullName.EndsWith('/')).ToList();
        SafeArchive.EnsureRoomFor(wanted, staging, limits with { MaxTotalBytes = long.MaxValue });
        Directory.CreateDirectory(staging);
        foreach (var entry in wanted)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var target = SafeArchive.ResolveEntryPath(staging, entry.FullName)
                ?? throw new InvalidDataException(CoreText.F("The backup holds a file with an unsafe name: {0}", entry.FullName));
            await SafeArchive.ExtractEntryAsync(entry, target, limits, cancellationToken).ConfigureAwait(false);
        }
    }

    private static bool IsRestored(string entryName)
    {
        var name = entryName.Replace('\\', '/');
        return name is "cantibeam.db" or "settings.json"
            || Folders.Any(f => name.StartsWith(f + "/", StringComparison.Ordinal));
    }

    // The restored settings, with the AI keys and assistant token of this computer's current settings.
    private static byte[] KeepSecrets(byte[] restored, byte[] current)
    {
        try
        {
            if (JsonNode.Parse(restored) is not JsonObject target || JsonNode.Parse(current) is not JsonObject source)
            {
                return restored;
            }

            foreach (var (key, value) in source.Where(p => SecretSettings.Contains(p.Key, StringComparer.OrdinalIgnoreCase)).ToArray())
            {
                target[key] = value?.DeepClone();
            }

            return LibraryBackup.Bytes(target);
        }
        catch (JsonException)
        {
            return restored;
        }
    }

    private static bool Move(string from, string to)
    {
        if (Directory.Exists(from))
        {
            Directory.Move(from, to);
            return true;
        }

        if (File.Exists(from))
        {
            File.Move(from, to);
            return true;
        }

        return false;
    }

    private static void TryMove(string from, string to)
    {
        try
        {
            if (Directory.Exists(to) || File.Exists(to))
            {
                return;
            }

            Move(from, to);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left in the restore folders, where it can still be found by hand.
        }
    }

    private static void TryDeleteFolder(string folder)
    {
        try
        {
            DeleteFolder(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Removed at the next restore.
        }
    }

    private static void DeleteFolder(string folder)
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
