using System.Globalization;

namespace Cantibeam.Core.Storage;

/// <summary>What kind of backup a file is, from its name.</summary>
public enum BackupKind
{
    /// <summary>Made by Cantibeam at startup; the oldest are deleted.</summary>
    Automatic,

    /// <summary>Made by Cantibeam just before a restore, with what was there then.</summary>
    BeforeRestore,

    /// <summary>Made with File > Back up library, or any other backup zip.</summary>
    Manual,
}

/// <summary>A backup zip found in a folder.</summary>
public sealed record BackupFile(string Path, DateTime Created, long Size, BackupKind Kind)
{
    public string Name => System.IO.Path.GetFileName(Path);

    public string SizeText => Security.SafeArchive.Size(Size);

    public string KindText => Kind switch
    {
        BackupKind.Automatic => CoreText.T("Automatic"),
        BackupKind.BeforeRestore => CoreText.T("Before a restore"),
        _ => CoreText.T("Made by hand"),
    };

    /// <summary>One line for screen readers: date, kind and size.</summary>
    public override string ToString() => $"{Created.ToString("g", CultureInfo.CurrentCulture)}, {KindText}, {SizeText}";
}

/// <summary>
/// The backups Cantibeam makes by itself when it starts, named with the date and time, of which only the newest
/// are kept. Backups made by hand or before a restore are never deleted.
/// </summary>
public static class AutomaticBackup
{
    public const string AutomaticPrefix = "Cantibeam automatic backup ";

    public const string BeforeRestorePrefix = "Cantibeam backup before restore ";

    public const int DefaultKeep = 10;

    public const int MaxKeep = 365;

    private const string StampFormat = "yyyy-MM-dd HHmmss";

    /// <summary>The folder automatic backups go to: the one chosen, or the backups folder in the data folder.</summary>
    public static string FolderFor(AppPaths paths, Settings.AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(settings);
        return string.IsNullOrWhiteSpace(settings.AutoBackupFolder) ? paths.BackupsDirectory : Path.GetFullPath(settings.AutoBackupFolder);
    }

    /// <summary>"Cantibeam automatic backup 2026-12-10 093012.zip".</summary>
    public static string FileName(DateTime now) => AutomaticPrefix + now.ToString(StampFormat, CultureInfo.InvariantCulture) + ".zip";

    /// <summary>"Cantibeam backup before restore 2026-12-10 093012.zip".</summary>
    public static string BeforeRestoreName(DateTime now) => BeforeRestorePrefix + now.ToString(StampFormat, CultureInfo.InvariantCulture) + ".zip";

    /// <summary>Whether there are Bibles, media or schedules (the song database is made at the first start, so it says little).</summary>
    public static bool HasFiles(AppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return new[] { paths.BiblesDirectory, paths.MediaDirectory, paths.SchedulesDirectory }
            .Any(d => Directory.Exists(d) && Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories).Any());
    }

    /// <summary>
    /// Makes an automatic backup in <paramref name="folder"/> and deletes the oldest automatic backups there so that
    /// <paramref name="keep"/> remain. Returns the new backup's path.
    /// </summary>
    public static async Task<string> RunAsync(AppPaths paths, string folder, int keep, DateTime now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, FileName(now));
        await LibraryBackup.CreateAsync(paths, file, cancellationToken: cancellationToken).ConfigureAwait(false);
        Prune(folder, keep);
        return file;
    }

    /// <summary>Deletes all but the newest <paramref name="keep"/> automatic backups in <paramref name="folder"/>; returns those deleted.</summary>
    public static IReadOnlyList<string> Prune(string folder, int keep)
    {
        if (!Directory.Exists(folder))
        {
            return [];
        }

        keep = Math.Clamp(keep, 1, MaxKeep);
        var deleted = new List<string>();
        // The date and time in the name sort in the order they were made.
        foreach (var old in Directory.EnumerateFiles(folder, AutomaticPrefix + "*.zip")
                     .Where(f => Stamp(Path.GetFileName(f), AutomaticPrefix) is not null)
                     .OrderByDescending(f => Path.GetFileName(f), StringComparer.Ordinal)
                     .Skip(keep))
        {
            try
            {
                File.Delete(old);
                deleted.Add(old);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Open in another program: it goes next time.
            }
        }

        return deleted;
    }

    /// <summary>The Cantibeam backups in the folders given, newest first (folders that do not exist are skipped).</summary>
    public static IReadOnlyList<BackupFile> List(params string[] folders)
    {
        var found = new List<BackupFile>();
        foreach (var folder in folders.Where(Directory.Exists).Select(Path.GetFullPath).Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal))
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*.zip"))
            {
                if (!LibraryBackup.IsBackup(file))
                {
                    continue;
                }

                var name = Path.GetFileName(file);
                var info = new FileInfo(file);
                var (kind, stamp) = Stamp(name, AutomaticPrefix) is { } a ? (BackupKind.Automatic, a)
                    : Stamp(name, BeforeRestorePrefix) is { } b ? (BackupKind.BeforeRestore, b)
                    : (BackupKind.Manual, info.LastWriteTime);
                found.Add(new BackupFile(file, stamp, info.Length, kind));
            }
        }

        return [.. found.OrderByDescending(f => f.Created)];
    }

    private static DateTime? Stamp(string name, string prefix) =>
        name.StartsWith(prefix, StringComparison.Ordinal) && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
        && DateTime.TryParseExact(name[prefix.Length..^4], StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var stamp)
            ? stamp
            : null;
}
