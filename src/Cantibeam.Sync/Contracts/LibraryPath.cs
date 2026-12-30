namespace Cantibeam.Sync.Contracts;

/// <summary>
/// The rules for library file names, checked on both sides: a name from the other side is never used as a path
/// unless it passes <see cref="IsValid"/>, so a crafted name cannot reach outside the library folders.
/// </summary>
public static class LibraryPath
{
    /// <summary>The longest file name accepted.</summary>
    public const int MaxFileNameLength = 200;

    /// <summary>
    /// The media folder of the standard presentations: PowerPoint and PDF files a church shows again and again, kept
    /// with the pictures and videos so every linked app has them. An app or portal from before them leaves the
    /// folder alone, because it does not take its names for valid.
    /// </summary>
    public const string PresentationsFolder = "presentations";

    /// <summary>The folders a media file may be in.</summary>
    public static IReadOnlyList<string> MediaFolders { get; } = ["images", "videos", PresentationsFolder];

    /// <summary>True for the library name of a standard presentation ("presentations/welcome.pptx").</summary>
    public static bool IsPresentation(string? name) =>
        name is not null && name.StartsWith(PresentationsFolder + "/", StringComparison.Ordinal) && IsValid(LibraryFileKind.Media, name);

    // Windows' reserved characters, refused on every system so a name works on every device.
    private static readonly System.Buffers.SearchValues<char> Forbidden = System.Buffers.SearchValues.Create("<>:\"/\\|?*");

    private static readonly string[] ReservedNames =
        ["CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"];

    /// <summary>
    /// True when <paramref name="name"/> is a safe library name for <paramref name="kind"/>: a bare file name for
    /// Bibles, "images/", "videos/" or "presentations/" and a bare file name for media.
    /// </summary>
    public static bool IsValid(LibraryFileKind kind, string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        var parts = name.Split('/');
        return kind switch
        {
            LibraryFileKind.Bible => parts.Length == 1 && IsValidFileName(parts[0]),
            LibraryFileKind.Media => parts.Length == 2 && MediaFolders.Contains(parts[0], StringComparer.Ordinal) && IsValidFileName(parts[1]),
            _ => false,
        };
    }

    /// <summary>True for a plain file name that is safe on Windows, Linux and macOS.</summary>
    public static bool IsValidFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > MaxFileNameLength || name.Trim() != name
            || name.StartsWith('.') || name.EndsWith('.') || name.IndexOfAny(Forbidden) >= 0 || name.Any(char.IsControl))
        {
            return false;
        }

        var stem = name.Split('.')[0];
        return !ReservedNames.Contains(stem, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The full local path of a library file under <paramref name="root"/>; throws for a name that is not valid.</summary>
    public static string ToLocalPath(string root, LibraryFileKind kind, string name)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (!IsValid(kind, name))
        {
            throw new ArgumentException("Not a valid library file name.", nameof(name));
        }

        var full = Path.GetFullPath(Path.Combine(root, name.Replace('/', Path.DirectorySeparatorChar)));
        var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        // Belt and braces: IsValid already rules this out.
        return full.StartsWith(rootFull, StringComparison.Ordinal) ? full : throw new ArgumentException("Not a valid library file name.", nameof(name));
    }
}
