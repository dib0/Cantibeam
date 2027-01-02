using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Cantibeam.App.ViewModels;
using Cantibeam.App.Views;
using Cantibeam.Core.Songs;

namespace Cantibeam.App.Services;

public sealed class DialogService(Window owner, AppServices services) : IDialogService
{
    public async Task<string?> OpenFileAsync(string title, params FileFilter[] filters)
    {
        var files = await PickAsync(title, filters, multiple: false);
        return files.Count > 0 ? files[0] : null;
    }

    public Task<IReadOnlyList<string>> OpenFilesAsync(string title, params FileFilter[] filters) =>
        PickAsync(title, filters, multiple: true);

    public async Task<string?> SaveFileAsync(string title, string suggestedName, params FileFilter[] filters)
    {
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            FileTypeChoices = ToFileTypes(filters),
            DefaultExtension = filters.FirstOrDefault()?.Patterns.FirstOrDefault()?.TrimStart('*'),
            SuggestedStartLocation = await StartFolderAsync(),
        });
        return file?.TryGetLocalPath();
    }

    public async Task<string?> PickFolderAsync(string title)
    {
        var folders = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, SuggestedStartLocation = await StartFolderAsync() });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    public Task ShowMessageAsync(string title, string message) => MessageWindow.ShowAsync(owner, title, message);

    public Task<bool> ConfirmAsync(string title, string message, string confirmText = "OK", string? cancelText = null) =>
        MessageWindow.ConfirmAsync(owner, title, message, confirmText, cancelText);

    public Task<UnsavedChoice> AskToSaveAsync(string title, string message) => MessageWindow.AskToSaveAsync(owner, title, message);

    public Task<string?> AskNameAsync(string title, string label, string name, string? hint = null) => new NameWindow(title, label, name, hint).ShowDialog<string?>(owner);

    public async Task<Song?> EditSongAsync(Song song)
    {
        var vm = await SongEditorAsync(song);
        return await ShowSongEditorAsync(vm) ? vm.ToSong() : null;
    }

    public async Task<ScheduleSongEdit?> EditScheduleSongAsync(Song song, bool isInLibrary)
    {
        var vm = await SongEditorAsync(song);
        vm.UseForSchedule(isInLibrary);
        return await ShowSongEditorAsync(vm) ? new ScheduleSongEdit(vm.ToSong(), vm.AlsoInLibrary) : null;
    }

    private async Task<SongEditorViewModel> SongEditorAsync(Song song) =>
        new(song, services.Themes, services.Settings.ToAiConfig(), services.Settings.TranslationPrompt, await services.Songs.SongBooksAsync(), services.Settings.OwnWords);

    private async Task<bool> ShowSongEditorAsync(SongEditorViewModel vm)
    {
        // Keep a copy of the song while it is edited, so the changes survive a crash.
        var last = SongFingerprint(vm.ToSong());
        var timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += async (_, _) =>
        {
            var current = vm.ToSong();
            var fingerprint = SongFingerprint(current);
            if (fingerprint == last)
            {
                return;
            }

            last = fingerprint;
            try
            {
                await services.Recovery.SaveSongDraftAsync(current, vm.IsForSchedule);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        };
        timer.Start();
        try
        {
            return await new SongEditorWindow { DataContext = vm }.ShowDialog<bool>(owner);
        }
        finally
        {
            timer.Stop();
            await services.Recovery.ClearSongDraftAsync();
        }
    }

    private static string SongFingerprint(Song song) =>
        string.Join('\u0001', song.Title, song.Author, song.Lyrics, song.Sequence, song.Copyright, song.Ccli, song.Year, song.Publisher, song.Key, song.Capo, song.Notes, song.ThemeName, song.SongBook, song.SongNumber, song.Links,
            string.Join('\u0002', song.Translations.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => t.Key + "\u0003" + t.Value)));

    public Task<T?> RunWithProgressAsync<T>(string title, string firstStep, Func<Action<string>, CancellationToken, Task<T>> work)
        where T : class => ProgressWindow.RunAsync(owner, title, firstStep, work);

    public Task<T?> RunWithProgressBarAsync<T>(string title, string text, Func<Action<string, double?>, CancellationToken, Task<T>> work)
        where T : class => ProgressBarWindow.RunAsync(owner, title, text, work);

    public async Task<bool> ShowOptionsAsync()
    {
        var screens = ProjectorHost.Describe(owner.Screens.All);
        var vm = new OptionsViewModel(services.Settings, screens, services.Themes.Select(t => t.Name), services.Bibles.All.Select(b => b.Name))
        {
            RemoteCertificateFingerprint = RemoteCertificate.TryFingerprint(services.Paths.RemoteCertificateFile) ?? string.Empty,
            DefaultBackupFolder = services.Paths.BackupsDirectory,
            MidiDeviceNames = new Midi.WinMmMidiInputs().Names(),
            MidiOutputNames = SignalSender.MidiOutputs(),
            PickFolder = () => PickFolderAsync(Loc.T("Folder for automatic backups")),
            PickFolderFor = PickFolderAsync,
            PickImage = () => OpenFileAsync(Loc.T("Choose the logo"), new FileFilter(Loc.T("Images"), "*.png", "*.jpg", "*.jpeg", "*.bmp", "*.gif", "*.webp")),
            CopyText = text => owner.Clipboard is { } clipboard ? Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, text) : Task.CompletedTask,
        };
        using var tester = new SignalSender(() => vm.MidiOutput?.Device);
        vm.SendSignal = tester.SendAsync;
        _ = vm.LoadSoundDevicesAsync(Task.Run(MediaPlayback.SoundDevices));
        var ok = await new OptionsWindow { DataContext = vm }.ShowDialog<bool>(owner);
        if (ok)
        {
            vm.Apply();
            MainWindow.ApplyUiTheme(services.Settings.UiTheme);
        }

        return ok;
    }

    public async Task ShowQueleaImportAsync()
    {
        using var vm = new QueleaImportViewModel(services);
        await new QueleaImportWindow { DataContext = vm }.ShowDialog<bool>(owner);
    }

    public async Task<AnnouncementViewModel?> EditAnnouncementAsync(string title, string text, string? backgroundPath = null, string? backgroundName = null, string? heading = null, string? link = null, int seconds = 0, bool startAgain = false)
    {
        var vm = new AnnouncementViewModel(title, text, backgroundPath, backgroundName) { OpenFile = (t, filter) => OpenFileAsync(t, filter), Heading = heading ?? string.Empty, Link = link ?? string.Empty, Timing = new SlideshowViewModel(title, seconds, startAgain, slides: true) };
        return await new AnnouncementWindow { DataContext = vm }.ShowDialog<bool>(owner) && vm.IsValid ? vm : null;
    }

    public Task<bool> ShowTemplatesAsync(TemplatesViewModel templates) =>
        new TemplatesWindow { DataContext = templates }.ShowDialog<bool>(owner);

    public async Task<PlanPickerViewModel?> ChoosePlanAsync(Import.Songs.PlanningCenterPlans client, string applicationId, bool sending = false)
    {
        var vm = new PlanPickerViewModel(client, applicationId, sending);
        return await new PlanPickerWindow { DataContext = vm }.ShowDialog<PlanChoice?>(owner) is not null ? vm : null;
    }

    public async Task<ItemActionsViewModel?> EditItemActionsAsync(ItemActionsViewModel editor) =>
        await new ItemActionsWindow { DataContext = editor }.ShowDialog<bool>(owner) ? editor : null;

    public async Task<SlideshowViewModel?> EditSlideshowAsync(string title, int seconds, bool startAgain, bool slides = false, Core.Schedules.PresentationItem? presentation = null)
    {
        using var vm = new SlideshowViewModel(title, seconds, startAgain, slides, presentation);
        _ = vm.LoadPicturesAsync();
        return await new SlideshowWindow { DataContext = vm }.ShowDialog<bool>(owner) ? vm : null;
    }

    public async Task<CountdownViewModel?> EditCountdownAsync(string title, Core.Schedules.CountdownSpec spec)
    {
        var vm = new CountdownViewModel(title, spec);
        return await new CountdownWindow { DataContext = vm }.ShowDialog<bool>(owner) ? vm : null;
    }

    private QuestionsWindow? _questions;

    public Task ShowQuestionsAsync(QuestionsViewModel questions)
    {
        if (_questions is { } open)
        {
            open.Activate();
            return Task.CompletedTask;
        }

        _questions = new QuestionsWindow { DataContext = questions };
        _questions.Closed += (_, _) => _questions = null;
        _questions.Show(owner);
        return Task.CompletedTask;
    }

    public async Task<DesignViewModel?> EditDesignAsync(string title, IReadOnlyList<Core.Schedules.DesignPage> pages, Core.Themes.Theme theme, int seconds, bool startAgain)
    {
        var vm = new DesignViewModel(title, pages, theme, seconds, startAgain)
        {
            PickPicture = () => OpenFileAsync(Loc.T("Choose a picture"), new FileFilter(Loc.T("Images"), "*.png", "*.jpg", "*.jpeg", "*.bmp", "*.gif", "*.webp")),
        };
        return await new DesignWindow { DataContext = vm }.ShowDialog<bool>(owner) ? vm : null;
    }

    public async Task<WebItemViewModel?> EditWebAsync(string title, string address)
    {
        var vm = new WebItemViewModel(title, address);
        return await new WebItemWindow { DataContext = vm }.ShowDialog<bool>(owner) && vm.IsValid ? vm : null;
    }

    public async Task ShowNoticesAsync(Core.Schedules.NoticeBoard board)
    {
        using var vm = new NoticesViewModel(board);
        await new NoticesWindow { DataContext = vm }.ShowDialog<bool>(owner);
    }

    public async Task<int> ShowSongImportAsync()
    {
        using var vm = new SongImportViewModel(services);
        await new SongImportWindow { DataContext = vm }.ShowDialog<bool>(owner);
        return vm.Imported;
    }

    public async Task ShowThemesAsync() =>
        await new ThemesWindow { DataContext = new ThemesViewModel(services, this) }.ShowDialog<bool>(owner);

    public async Task<SongSheetViewModel?> ShowSongSheetOptionsAsync(IReadOnlyList<Song> songs)
    {
        var vm = new SongSheetViewModel(songs);
        return await new SongSheetWindow { DataContext = vm }.ShowDialog<bool>(owner) ? vm : null;
    }

    public async Task ShowSongUsageAsync()
    {
        var vm = new SongUsageViewModel(services.Songs, this, services.Settings.ChurchCcliNumber);
        var window = new SongUsageWindow { DataContext = vm };
        window.Opened += async (_, _) => await vm.LoadCommand.ExecuteAsync(null);
        await window.ShowDialog<bool>(owner);
    }

    public async Task ShowDuplicatesAsync()
    {
        var vm = new DuplicatesViewModel(services.Songs, this);
        var window = new DuplicatesWindow { DataContext = vm };
        window.Opened += async (_, _) => await vm.LoadCommand.ExecuteAsync(null);
        await window.ShowDialog<bool>(owner);
    }

    public async Task ShowSongDetailsAsync()
    {
        var vm = new SongDetailsViewModel(services.Songs, this, services.Settings.ToAiConfig());
        var window = new SongDetailsWindow { DataContext = vm };
        window.Opened += async (_, _) => await vm.LoadCommand.ExecuteAsync(null);
        await window.ShowDialog<bool>(owner);
    }

    public async Task ShowSongSuggestionsAsync(Core.Settings.AiConfig ai, Action<Song> add)
    {
        var window = new SongSuggestionsWindow { DataContext = new SongSuggestionsViewModel(services.Songs, ai, add) };
        await window.ShowDialog<bool>(owner);
    }

    public async Task ShowReportsAsync(Core.Reports.ReportKind kind)
    {
        var vm = new ReportsViewModel(services.Songs, this, kind, services.Settings.DefaultReportPeriod, services.Settings.ChurchCcliNumber);
        var window = new ReportsWindow { DataContext = vm };
        window.Opened += async (_, _) => await vm.LoadCommand.ExecuteAsync(null);
        await window.ShowDialog<bool>(owner);
    }

    public async Task<Core.Schedules.ScheduleItem?> ShowServiceCheckAsync(Func<Task<IReadOnlyList<Core.Schedules.CheckFinding>>> check)
    {
        var vm = new ServiceCheckViewModel(check);
        var window = new ServiceCheckWindow { DataContext = vm };
        window.Opened += async (_, _) => await vm.CheckCommand.ExecuteAsync(null);
        await window.ShowDialog<bool>(owner);
        return vm.Chosen;
    }

    public async Task<Core.Schedules.ScheduleItem?> ShowRehearsalAsync(RehearsalViewModel rehearsal)
    {
        await new RehearsalWindow { DataContext = rehearsal }.ShowDialog<bool>(owner);
        return rehearsal.Chosen;
    }

    public async Task<string?> ShowRestoreBackupAsync(IReadOnlyList<Core.Storage.BackupFile> backups, string folder)
    {
        var vm = new RestoreBackupViewModel(backups, folder, this);
        await new RestoreBackupWindow { DataContext = vm }.ShowDialog<bool>(owner);
        return vm.Chosen;
    }

    public Task<bool> RestartAsync() => owner is MainWindow main ? main.RestartAsync() : Task.FromResult(false);

    public async Task OpenWebPageAsync(Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.Scheme is not ("http" or "https") || !await owner.Launcher.LaunchUriAsync(address))
        {
            throw new InvalidOperationException(Loc.F("No browser could be opened. Open {0} yourself.", address.AbsoluteUri));
        }
    }

    public async Task ShowPortalAsync(PortalViewModel portal)
    {
        var window = new PortalWindow { DataContext = portal };
        window.Opened += async (_, _) => await portal.LoadCommand.ExecuteAsync(null);
        portal.ScheduleOpened += (_, _) => window.Close(true);
        await window.ShowDialog<bool>(owner);
    }

    public async Task OpenExternallyAsync(string path) =>
        await owner.Launcher.LaunchFileInfoAsync(new FileInfo(path));

    private async Task<IReadOnlyList<string>> PickAsync(string title, FileFilter[] filters, bool multiple)
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = multiple,
            FileTypeFilter = ToFileTypes(filters),
            SuggestedStartLocation = await StartFolderAsync(),
        });
        return [.. files.Select(f => f.TryGetLocalPath()).OfType<string>()];
    }

    private async Task<IStorageFolder?> StartFolderAsync() =>
        services.Settings.LastScheduleDirectory is { } dir && Directory.Exists(dir)
            ? await owner.StorageProvider.TryGetFolderFromPathAsync(dir)
            : null;

    private static List<FilePickerFileType> ToFileTypes(FileFilter[] filters) =>
    [
        .. filters.Select(f => new FilePickerFileType(f.Name) { Patterns = f.Patterns }),
        FilePickerFileTypes.All,
    ];
}
