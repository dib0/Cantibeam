using Cantibeam.Core.Songs;

namespace Cantibeam.App.Services;

public sealed record FileFilter(string Name, params string[] Patterns);

/// <summary>UI interactions the view models need, implemented by the views.</summary>
public interface IDialogService
{
    Task<string?> OpenFileAsync(string title, params FileFilter[] filters);

    Task<IReadOnlyList<string>> OpenFilesAsync(string title, params FileFilter[] filters);

    Task<string?> SaveFileAsync(string title, string suggestedName, params FileFilter[] filters);

    /// <summary>Asks for a folder; null when cancelled.</summary>
    Task<string?> PickFolderAsync(string title);

    Task ShowMessageAsync(string title, string message);

    /// <summary>Asks a question; true for the confirm button. <paramref name="cancelText"/> null shows Cancel.</summary>
    Task<bool> ConfirmAsync(string title, string message, string confirmText = "OK", string? cancelText = null);

    Task<Song?> EditSongAsync(Song song);

    Task<bool> ShowOptionsAsync();

    Task ShowQueleaImportAsync();

    Task<ViewModels.AnnouncementViewModel?> EditAnnouncementAsync(string title, string text, string? backgroundPath = null, string? backgroundName = null, string? heading = null, string? link = null);

    Task<ViewModels.CountdownViewModel?> EditCountdownAsync(string title, Core.Schedules.CountdownSpec spec);

    Task ShowNoticesAsync(Core.Schedules.NoticeBoard board);

    /// <summary>Shows the song import dialog; returns the number of songs imported.</summary>
    Task<int> ShowSongImportAsync();

    Task ShowThemesAsync();

    /// <summary>Asks how to print song sheets; null when cancelled.</summary>
    Task<ViewModels.SongSheetViewModel?> ShowSongSheetOptionsAsync(IReadOnlyList<Song> songs);

    /// <summary>
    /// Runs a longer task while a window lists its steps, with a Stop button. Returns the result, or null when the
    /// user stopped it; other exceptions are passed on.
    /// </summary>
    Task<T?> RunWithProgressAsync<T>(string title, string firstStep, Func<Action<string>, CancellationToken, Task<T>> work)
        where T : class;

    /// <summary>Edits a group of pictures: its name, and whether it moves on by itself and starts again.</summary>
    Task<ViewModels.SlideshowViewModel?> EditSlideshowAsync(string title, int seconds, bool startAgain);

    /// <summary>Asks for a Planning Center token and an upcoming plan; null when cancelled.</summary>
    /// <summary>Shows the templates; true when the user chose one to start a schedule from.</summary>
    Task<bool> ShowTemplatesAsync(ViewModels.TemplatesViewModel templates);

    Task<ViewModels.PlanPickerViewModel?> ChoosePlanAsync(Import.Songs.PlanningCenterPlans client, string applicationId, bool sending = false);

    /// <summary>Shows the song usage log, with the report for CCLI.</summary>
    Task ShowSongUsageAsync();

    /// <summary>Shows the reports window, opened on <paramref name="kind"/>.</summary>
    Task ShowReportsAsync(Core.Reports.ReportKind kind);

    /// <summary>
    /// Shows the pre-service check, which runs <paramref name="check"/> when it opens and on Check again.
    /// Returns the schedule item the user chose to go to, or null.
    /// </summary>
    Task<Core.Schedules.ScheduleItem?> ShowServiceCheckAsync(Func<Task<IReadOnlyList<Core.Schedules.CheckFinding>>> check);

    /// <summary>Shows the rehearsal on this computer's screen; returns the schedule item the user chose to go to, or null.</summary>
    Task<Core.Schedules.ScheduleItem?> ShowRehearsalAsync(ViewModels.RehearsalViewModel rehearsal);

    /// <summary>Opens a web page in the user's browser.</summary>
    Task OpenWebPageAsync(Uri address);

    /// <summary>Shows the Portal window: the link with a Cantibeam Portal and its schedules.</summary>
    Task ShowPortalAsync(ViewModels.PortalViewModel portal);

    /// <summary>Opens a file in the program the system associates with it (a PDF viewer, for example).</summary>
    Task OpenExternallyAsync(string path);

    /// <summary>Lists the backups to choose one to restore; returns its path, or null when cancelled.</summary>
    Task<string?> ShowRestoreBackupAsync(IReadOnlyList<Core.Storage.BackupFile> backups, string folder);

    /// <summary>
    /// Closes Cantibeam (asking about an unsaved schedule as usual) and starts it again. Returns false when the user
    /// chose to stay.
    /// </summary>
    Task<bool> RestartAsync();
}

/// <summary>Shows and hides the projector and stage windows.</summary>
public interface IProjectorHost
{
    bool IsProjectorOpen { get; }

    void ShowProjector();

    void HideProjector();

    void ApplyScreenSettings();

    /// <summary>The screens connected now, in the order the system lists them.</summary>
    IReadOnlyList<Core.Settings.ScreenInfo> Screens { get; }

    /// <summary>The index in <see cref="Screens"/> of the screen the main window is on.</summary>
    int? MainWindowScreen { get; }
}
