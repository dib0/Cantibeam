using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace Cantibeam.Core.Storage;

/// <summary>
/// A zip of everything needed to set Cantibeam up again: the song database (copied consistently while it is open),
/// settings, Bibles, media, pictures unpacked from schedules and the schedules folder. Files that are made again
/// (cache), logs, crash copies and the remote certificate stay out, and so do AI keys and the assistant token,
/// so a backup that leaves the computer holds no secrets. To restore, unzip it as the data folder.
/// </summary>
public static class LibraryBackup
{
    /// <summary>The file at the top of a backup that says what it is.</summary>
    public const string ManifestName = "cantibeam-backup.json";

    // Settings that are secrets: protected for this computer only, and not to be carried around in a zip.
    internal static readonly string[] SecretSettings = ["AiApiKeys", "McpToken", "StandbyToken", "ApiBibleKey"];

    /// <summary>A file name such as "Cantibeam backup 2026-12-09.zip".</summary>
    public static string SuggestedName(DateTime today) => $"Cantibeam backup {today:yyyy-MM-dd}.zip";

    /// <summary>Writes the backup of <paramref name="paths"/> to <paramref name="zipFile"/>; returns how many files it holds.</summary>
    public static async Task<int> CreateAsync(AppPaths paths, string zipFile, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentException.ThrowIfNullOrWhiteSpace(zipFile);
        var target = Path.GetFullPath(zipFile);
        if (IsInside(target, paths.Root) && !IsInside(target, paths.BackupsDirectory))
        {
            // The zip would take itself in.
            throw new IOException(CoreText.T("Save the backup outside the Cantibeam data folder."));
        }

        var temp = target + ".partial";
        var databaseCopy = Path.Combine(Path.GetTempPath(), $"cantibeam-backup-{Guid.NewGuid():N}.db");
        try
        {
            var count = await Task.Run(() =>
            {
                using var zip = ZipFile.Open(temp, ZipArchiveMode.Create);
                var files = 0;
                Write(zip, ManifestName, Bytes(new JsonObject
                {
                    ["application"] = "Cantibeam",
                    ["created"] = DateTimeOffset.Now.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                    ["restore"] = "Close Cantibeam, then unzip this file as the Cantibeam data folder.",
                }));

                if (File.Exists(paths.DatabaseFile))
                {
                    progress?.Report(CoreText.T("Copying the song library"));
                    CopyDatabase(paths.DatabaseFile, databaseCopy);
                    zip.CreateEntryFromFile(databaseCopy, Path.GetFileName(paths.DatabaseFile), CompressionLevel.Optimal);
                    files++;
                }

                if (File.Exists(paths.SettingsFile))
                {
                    Write(zip, Path.GetFileName(paths.SettingsFile), WithoutSecrets(File.ReadAllBytes(paths.SettingsFile)));
                    files++;
                }

                foreach (var folder in new[] { paths.BiblesDirectory, paths.MediaDirectory, paths.EmbeddedMediaDirectory, paths.SchedulesDirectory })
                {
                    if (!Directory.Exists(folder))
                    {
                        continue;
                    }

                    progress?.Report(CoreText.F("Adding {0}", Path.GetFileName(folder)));
                    foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var name = Path.GetRelativePath(paths.Root, file).Replace('\\', '/');
                        // Media is already compressed: storing it is as small and much faster.
                        zip.CreateEntryFromFile(file, name, IsCompressed(file) ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
                        files++;
                    }
                }

                return files;
            }, cancellationToken).ConfigureAwait(false);

            File.Move(temp, target, overwrite: true);
            return count;
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TryDelete(temp);
            TryDelete(databaseCopy);
        }
    }

    /// <summary>Whether <paramref name="zipFile"/> is a Cantibeam backup.</summary>
    public static bool IsBackup(string zipFile)
    {
        try
        {
            using var zip = ZipFile.OpenRead(zipFile);
            return zip.GetEntry(ManifestName) is not null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // The SQLite backup API copies a consistent database even while Cantibeam is writing to it.
    private static void CopyDatabase(string source, string destination)
    {
        using var from = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = source, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        using var to = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = destination, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString());
        from.Open();
        to.Open();

        // Unlike a query, the copy does not wait by itself for a lock, such as the short one while the last
        // connection to the database closes and puts the write-ahead log away.
        using (var wait = from.CreateCommand())
        {
            wait.CommandText = "PRAGMA busy_timeout = 10000;";
            wait.ExecuteNonQuery();
        }

        from.BackupDatabase(to);
        using var cmd = to.CreateCommand();
        // One file: no write-ahead log next to it in the zip.
        cmd.CommandText = "PRAGMA journal_mode = DELETE;";
        cmd.ExecuteNonQuery();
    }

    private static byte[] WithoutSecrets(byte[] settings)
    {
        try
        {
            if (JsonNode.Parse(settings) is not JsonObject json)
            {
                return settings;
            }

            foreach (var key in json.Select(p => p.Key).Where(k => SecretSettings.Contains(k, StringComparer.OrdinalIgnoreCase)).ToArray())
            {
                json.Remove(key);
            }

            return Bytes(json);
        }
        catch (JsonException)
        {
            // Unreadable settings are no use to restore either; leave them out rather than risk a secret.
            return "{}"u8.ToArray();
        }
    }

    /// <summary>The JSON as indented UTF-8.</summary>
    internal static byte[] Bytes(JsonNode json)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            json.WriteTo(writer);
        }

        return buffer.ToArray();
    }

    private static void Write(ZipArchive zip, string name, byte[] bytes)
    {
        using var stream = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
        stream.Write(bytes);
    }

    private static bool IsCompressed(string file) => Path.GetExtension(file).ToLowerInvariant() is
        ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".mp4" or ".mov" or ".mkv" or ".webm" or ".avi" or ".m4v" or ".mp3" or ".m4a" or ".aac" or ".ogg" or ".zip" or ".pptx" or ".docx";

    /// <summary>Whether <paramref name="file"/> lies somewhere in <paramref name="folder"/>.</summary>
    internal static bool IsInside(string file, string folder)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        return file.StartsWith(root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A temporary file left behind does no harm.
        }
    }
}
