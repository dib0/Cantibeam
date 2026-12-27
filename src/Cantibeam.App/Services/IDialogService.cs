using Cantibeam.Core.Songs;

namespace Cantibeam.App.Services;

public sealed record FileFilter(string Name, params string[] Patterns);

/// <summary>An edited song of the schedule.</summary>
/// <param name="Song">The song as edited.</param>
/// <param name="InLibrary">True to save it in the library too.</param>
public sealed record ScheduleSongEdit(Song Song, bool InLibrary);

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

    /// <summary>Asks for a name, starting from <paramref name="name"/>; null when cancelled. <paramref name="hint"/> is a line of explanation below it.</summary>
    Task<string?> AskNameAsync(string title, string label, string name, string? hint = null);

    /// <summary>Asks whether to save changes before they are lost: save, do not save, or cancel what was going to happen.</summary>
    Task<UnsavedChoice> AskToSaveAsync(string title, string message);

    Task<Song?> EditSongAsync(Song song);

    /// <summary>
    /// Edits the schedule's copy of a song, with a choice to change the library too; null when cancelled.
    /// </summary>
    /// <param name="song">The schedule's copy, or a recovered draft of it.</param>
    /// <param name="isInLibrary">Whether the library has this song; if not, the choice is to add it.</param>
    Task<ScheduleSongEdit?> EditScheduleSongAsync(Song song, bool isInLibrary);

    Task<bool> ShowOptionsAsync();

    Task ShowQueleaImportAsync();

    Task<ViewModels.AnnouncementViewModel?> EditAnnouncementAsync(string title, string text, string? backgroundPath = null, string? backgroundName = null, string? heading = null, string? link = null, int seconds = 0, bool startAgain = false);

    Task<ViewModels.CountdownViewModel?> EditCountdownAsync(string title, Core.Schedules.CountdownSpec spec);

    /// <summary>Edits a web page or stream; null when cancelled.</summary>
    /// <summary>The questions from the phones; the window stays open beside the main window.</summary>
    Task ShowQuestionsAsync(ViewModels.QuestionsViewModel questions);

    /// <summary>Edits slides of your own; null when cancelled.</summary>
    Task<ViewModels.DesignViewModel?> EditDesignAsync(string title, IReadOnlyList<Core.Schedules.DesignPage> pages, Core.Themes.Theme theme, int seconds, bool startAgain);

    Task<ViewModels.WebItemViewModel?> EditWebAsync(string title, string address);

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

    /// <summary>
    /// Runs a longer task, such as a download, while a window shows a line of text and a progress bar, with a Cancel
    /// button. The work reports the text and how far it is, from 0 to 1, or null while that is not known. Returns
    /// the result, or null when the user cancelled; other exceptions are passed on.
    /// </summary>
    Task<T?> RunWithProgressBarAsync<T>(string title, string text, Func<Action<string, double?>, CancellationToken, Task<T>> work)
        where T : class;

    /// <summary>Edits what an item does when it goes live and ends; null when cancelled.</summary>
    Task<ViewModels.ItemActionsViewModel?> EditItemActionsAsync(ViewModels.ItemActionsViewModel editor);

    /// <summary>Edits whether a group of pictures, or with <paramref name="slides"/> a presentation, moves on by itself and starts again; a group also has a name, and of a <paramref name="presentation"/> the slides to show are chosen.</summary>
    Task<ViewModels.SlideshowViewModel?> EditSlideshowAsync(string title, int seconds, bool startAgain, bool slides = false, Core.Schedules.PresentationItem? presentation = null);

    /// <summary>Asks for a Planning Center token and an upcoming plan; null when cancelled.</summary>
    /// <summary>Shows the templates; true when the user chose one to start a schedule from.</summary>
    Task<bool> ShowTemplatesAsync(ViewModels.TemplatesViewModel templates);

    Task<ViewModels.PlanPickerViewModel?> ChoosePlanAsync(Import.Songs.PlanningCenterPlans client, string applicationId, bool sending = false);

    /// <summary>Shows the song usage log, with the report for CCLI.</summary>
    Task ShowSongUsageAsync();

    /// <summary>Shows the songs that are in the library more than once, to delete copies.</summary>
    Task ShowDuplicatesAsync();

    /// <summary>Looks for details that songs lack, such as the author and the CCLI number, to go through and save.</summary>
    Task ShowSongDetailsAsync();

    /// <summary>Asks the AI service which songs of the library fit a theme; <paramref name="add"/> puts one in the schedule.</summary>
    Task ShowSongSuggestionsAsync(Core.Settings.AiConfig ai, Action<Song> add);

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

    /// <summary>Why an NDI source that is wanted is not sent; null when all is well.</summary>
    string? NdiProblem { get; }
}
