namespace Cantibeam.Core.Storage;

/// <summary>
/// Locations of user data. Defaults to the per-user application data folder
/// (%APPDATA%\Cantibeam on Windows, ~/.config/Cantibeam on Linux). Set CANTIBEAM_HOME, or place
/// a file named "portable" next to the executable, to keep data elsewhere.
/// </summary>
public sealed class AppPaths
{
    public AppPaths(string root)
    {
        Root = Path.GetFullPath(root);
    }

    public string Root { get; }
    public string DatabaseFile => Path.Combine(Root, "cantibeam.db");
    public string SettingsFile => Path.Combine(Root, "settings.json");

    /// <summary>The place and size of the main window on this computer; not part of a backup.</summary>
    public string WindowFile => Path.Combine(Root, "window.json");

    /// <summary>What the last portal sync saw; without it the next sync compares everything and deletes nothing.</summary>
    public string PortalSyncStateFile => Path.Combine(Root, "portal-sync.json");
    public string BiblesDirectory => Path.Combine(Root, "bibles");
    public string MediaDirectory => Path.Combine(Root, "media");
    public string ImagesDirectory => Path.Combine(MediaDirectory, "images");
    public string VideosDirectory => Path.Combine(MediaDirectory, "videos");

    /// <summary>
    /// The standard presentations: PowerPoint and PDF files that are shown again and again. Part of the media folder,
    /// so the Media tab lists them, backups take them along and a portal shares them with the other computers.
    /// </summary>
    public string PresentationsDirectory => Path.Combine(MediaDirectory, "presentations");

    /// <summary>Copies of sheet music that songs of the library use.</summary>
    public string SheetMusicDirectory => Path.Combine(MediaDirectory, "sheets");
    public string SchedulesDirectory => Path.Combine(Root, "schedules");

    /// <summary>Saved schedule templates; inside the schedules folder, so backups take them along.</summary>
    public string TemplatesDirectory => Path.Combine(SchedulesDirectory, "templates");

    /// <summary>
    /// Media unpacked from opened schedule files, named by content hash. Kept out of the media folder, so
    /// those names do not show in the Media tab.
    /// </summary>
    public string EmbeddedMediaDirectory => Path.Combine(Root, "embedded");
    public string LogsDirectory => Path.Combine(Root, "logs");

    /// <summary>Where automatic backups go unless another folder is chosen (never itself backed up).</summary>
    public string BackupsDirectory => Path.Combine(Root, "backups");

    /// <summary>The certificate the remote control is served with over HTTPS.</summary>
    public string RemoteCertificateFile => Path.Combine(Root, "remote-certificate.pfx.protected");

    /// <summary>Files that can be made again, such as presentation pages rendered to pictures.</summary>
    public string CacheDirectory => Path.Combine(Root, "cache");

    /// <summary>Copies of unsaved work, so it can be restored after a crash.</summary>
    public string RecoveryDirectory => Path.Combine(Root, "recovery");

    public static AppPaths Resolve()
    {
        var env = Environment.GetEnvironmentVariable("CANTIBEAM_HOME");
        if (!string.IsNullOrWhiteSpace(env))
        {
            return new AppPaths(env);
        }

        var baseDir = AppContext.BaseDirectory;
        if (File.Exists(Path.Combine(baseDir, "portable")))
        {
            return new AppPaths(Path.Combine(baseDir, "data"));
        }

        // macOS keeps program data in ~/Library/Application Support, which .NET calls LocalApplicationData there.
        var appData = Environment.GetFolderPath(OperatingSystem.IsMacOS() ? Environment.SpecialFolder.LocalApplicationData : Environment.SpecialFolder.ApplicationData,
            Environment.SpecialFolderOption.Create);
        return new AppPaths(Path.Combine(appData, "Cantibeam"));
    }

    public void EnsureCreated()
    {
        foreach (var dir in (string[])[Root, BiblesDirectory, ImagesDirectory, VideosDirectory, SchedulesDirectory, LogsDirectory, RecoveryDirectory])
        {
            Directory.CreateDirectory(dir);
        }

        // Data folders hold the song database; keep them private to the user on Unix.
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
