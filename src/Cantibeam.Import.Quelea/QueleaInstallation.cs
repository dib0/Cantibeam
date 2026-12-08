namespace Cantibeam.Import.Quelea;

/// <summary>A Quelea user-data folder (normally ~/.quelea) and the files Cantibeam can import from it.</summary>
public sealed class QueleaInstallation
{
    private QueleaInstallation(string home)
    {
        Home = home;
    }

    public string Home { get; }

    /// <summary>Base path of the song database (Quelea 2014+ uses database_new).</summary>
    public string? DatabaseBasePath
    {
        get
        {
            foreach (var name in (string[])["database_new", "database"])
            {
                var basePath = Path.Combine(Home, name, name);
                if (File.Exists(basePath + ".script") || File.Exists(basePath + ".log"))
                {
                    return basePath;
                }
            }

            return null;
        }
    }

    public string BiblesDirectory => Path.Combine(Home, "bibles");
    public string ThemesDirectory => Path.Combine(Home, "themes");
    public string ImagesDirectory => Path.Combine(Home, "img");
    public string VideosDirectory => Path.Combine(Home, "vid");
    public string PropertiesFile => Path.Combine(Home, "quelea.properties");

    /// <summary>True when Quelea holds the database lock, meaning it is probably running.</summary>
    public bool IsLikelyRunning => DatabaseBasePath is { } b && File.Exists(b + ".lck");

    public static QueleaInstallation? TryOpen(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            return null;
        }

        var full = Path.GetFullPath(folder);
        // Accept the .quelea folder itself or its parent (the user's home).
        foreach (var candidate in (string[])[full, Path.Combine(full, ".quelea")])
        {
            var install = new QueleaInstallation(candidate);
            if (Directory.Exists(candidate) && (install.DatabaseBasePath is not null || File.Exists(install.PropertiesFile)))
            {
                return install;
            }
        }

        return null;
    }

    /// <summary>Looks in the standard places: home folder, Snap and Flatpak sandboxes.</summary>
    public static IReadOnlyList<QueleaInstallation> Discover() =>
        Discover(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    /// <summary>Looks in the standard places under the given home folder.</summary>
    internal static IReadOnlyList<QueleaInstallation> Discover(string home)
    {
        var candidates = new List<string>
        {
            Path.Combine(home, ".quelea"),
            Path.Combine(home, "snap", "quelea", "current", ".quelea"),
            Path.Combine(home, "snap", "quelea", "common", ".quelea"),
            Path.Combine(home, ".var", "app", "org.quelea.Quelea", ".quelea"),
            Path.Combine(home, ".var", "app", "org.quelea.Quelea", "data", ".quelea"),
        };
        return candidates
            .Select(TryOpen)
            .OfType<QueleaInstallation>()
            .DistinctBy(i => i.Home, OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToArray();
    }
}
