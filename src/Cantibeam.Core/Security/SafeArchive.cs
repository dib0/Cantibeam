using System.IO.Compression;

namespace Cantibeam.Core.Security;

/// <summary>Limits applied when reading archives from untrusted sources.</summary>
public sealed record ArchiveLimits
{
    public int MaxEntries { get; init; } = 10_000;
    public long MaxEntryBytes { get; init; } = 2L * 1024 * 1024 * 1024;
    public long MaxTotalBytes { get; init; } = 8L * 1024 * 1024 * 1024;

    /// <summary>Rejects entries whose uncompressed size is far larger than their compressed size.</summary>
    public int MaxCompressionRatio { get; init; } = 200;

    /// <summary>Disk space that must stay free after extracting, so the computer keeps working.</summary>
    public long MinFreeBytes { get; init; } = 1L * 1024 * 1024 * 1024;

    public static ArchiveLimits Default { get; } = new();
}

/// <summary>
/// Extracts zip entries without zip-slip (path traversal), symlink or decompression-bomb issues.
/// Quelea wrote schedule resources to whatever path the archive named; Cantibeam never does.
/// </summary>
public static class SafeArchive
{
    /// <summary>
    /// Returns the full path an entry would extract to under <paramref name="targetDirectory"/>,
    /// or null when the entry name is absolute, escapes the directory, or is otherwise unsafe.
    /// </summary>
    public static string? ResolveEntryPath(string targetDirectory, string entryName)
    {
        if (string.IsNullOrWhiteSpace(entryName) || entryName.Contains('\0', StringComparison.Ordinal))
        {
            return null;
        }

        var normalised = entryName.Replace('\\', '/');
        if (normalised.StartsWith('/') || (normalised.Length > 1 && normalised[1] == ':'))
        {
            return null;
        }

        var segments = normalised.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments.Any(s => s is "." or ".." || s.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || s.EndsWith('.') || s.EndsWith(' ')))
        {
            return null;
        }

        var root = Path.GetFullPath(targetDirectory);
        var full = Path.GetFullPath(Path.Combine([root, .. segments]));
        var rootWithSep = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        return full.StartsWith(rootWithSep, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ? full : null;
    }

    /// <summary>
    /// Checks, before anything is extracted, that <paramref name="entries"/> together stay within
    /// <see cref="ArchiveLimits.MaxTotalBytes"/> and fit on the disk of <paramref name="directory"/> with
    /// <see cref="ArchiveLimits.MinFreeBytes"/> to spare; throws <see cref="IOException"/> with a message for the user.
    /// </summary>
    public static void EnsureRoomFor(IEnumerable<ZipArchiveEntry> entries, string directory, ArchiveLimits limits)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(limits);
        var total = entries.Sum(e => e.Length);
        if (total > limits.MaxTotalBytes)
        {
            throw new IOException(CoreText.F("Its media are {0} in all, more than the {1} Cantibeam accepts.", Size(total), Size(limits.MaxTotalBytes)));
        }

        long free;
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(directory));
            if (string.IsNullOrEmpty(root))
            {
                return;
            }

            free = new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return; // Unknown free space: the extraction itself reports a full disk.
        }

        if (free - total < limits.MinFreeBytes)
        {
            throw new IOException(CoreText.F("There is not enough free disk space: its media need {0}, and {1} is free.", Size(total), Size(free)));
        }
    }

    /// <summary>A size for people: 12 KB, 3.4 MB, 1.2 GB.</summary>
    public static string Size(long bytes) => bytes switch
    {
        < 1024 * 1024 => string.Format(System.Globalization.CultureInfo.CurrentCulture, "{0:0} KB", Math.Ceiling(bytes / 1024.0)),
        < 1024L * 1024 * 1024 => string.Format(System.Globalization.CultureInfo.CurrentCulture, "{0:0.0} MB", bytes / (1024.0 * 1024)),
        _ => string.Format(System.Globalization.CultureInfo.CurrentCulture, "{0:0.0} GB", bytes / (1024.0 * 1024 * 1024)),
    };

    public static void ValidateEntry(ZipArchiveEntry entry, ArchiveLimits limits)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(limits);
        if (entry.Length > limits.MaxEntryBytes)
        {
            throw new InvalidDataException($"Archive entry '{entry.FullName}' is too large.");
        }

        if (entry.CompressedLength > 0 && entry.Length / Math.Max(1, entry.CompressedLength) > limits.MaxCompressionRatio && entry.Length > 1024 * 1024)
        {
            throw new InvalidDataException($"Archive entry '{entry.FullName}' has a suspicious compression ratio.");
        }

        // Unix symlinks are stored with S_IFLNK in the high bits of the external attributes.
        const int SymlinkMask = 0xA000 << 16;
        if ((entry.ExternalAttributes & 0xF000 << 16) == SymlinkMask)
        {
            throw new InvalidDataException($"Archive entry '{entry.FullName}' is a symbolic link.");
        }
    }

    /// <summary>Copies an entry to disk, enforcing the declared size even if the header lies.</summary>
    public static async Task ExtractEntryAsync(ZipArchiveEntry entry, string destination, ArchiveLimits limits, CancellationToken cancellationToken)
    {
        ValidateEntry(entry, limits);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temp = destination + ".partial";
        try
        {
            await using (var input = await entry.OpenAsync(cancellationToken).ConfigureAwait(false))
            await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > limits.MaxEntryBytes || total > entry.Length + 1)
                    {
                        throw new InvalidDataException($"Archive entry '{entry.FullName}' is larger than declared.");
                    }

                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                }
            }

            File.Move(temp, destination, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }
}
