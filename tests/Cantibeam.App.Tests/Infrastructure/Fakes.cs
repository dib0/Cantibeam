using Cantibeam.App.Services;
using Cantibeam.App.ViewModels;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;

namespace Cantibeam.App.Tests;

/// <summary>Answers the view models' questions from scripts and records what was asked.</summary>
internal sealed class FakeDialogs : IDialogService
{
    public Queue<string?> OpenFileResults { get; } = new();
    public Queue<IReadOnlyList<string>> OpenFilesResults { get; } = new();
    public Queue<string?> SaveFileResults { get; } = new();
    public Queue<string?> PickFolderResults { get; } = new();

    public Task<string?> PickFolderAsync(string title) => Task.FromResult(PickFolderResults.Count > 0 ? PickFolderResults.Dequeue() : null);
    public Queue<bool> ConfirmResults { get; } = new();

    public List<(string Title, string Message)> Messages { get; } = [];
    public List<(string Title, string Message, string ConfirmText)> Confirms { get; } = [];
    public List<(string Title, FileFilter[] Filters)> FileRequests { get; } = [];
    public List<string> SaveSuggestions { get; } = [];
    public List<string> OpenedExternally { get; } = [];
    public List<string> ProgressSteps { get; } = [];
    public List<Song> EditedSongs { get; } = [];

    public Func<Song, Song?> EditSong { get; set; } = _ => null;

    /// <summary>The choice to change the library too, when a song of the schedule is edited.</summary>
    public bool EditInLibrary { get; set; }

    /// <summary>For each edited song of the schedule, whether the library was said to have it.</summary>
    public List<bool> ScheduleSongsInLibrary { get; } = [];
    public Func<string, string, AnnouncementViewModel?> EditAnnouncement { get; set; } = (_, _) => null;
    public Func<string, CountdownSpec, CountdownViewModel?> EditCountdown { get; set; } = (_, _) => null;
    public Func<IReadOnlyList<Song>, SongSheetViewModel?> SongSheet { get; set; } = songs => new SongSheetViewModel(songs);
    public Func<bool> Options { get; set; } = () => false;
    public int SongImportResult { get; set; }

    /// <summary>Stops the next progress task, as the Stop button does.</summary>
    public bool StopProgress { get; set; }

    public int QueleaImports { get; private set; }
    public int ThemesShown { get; private set; }
    public NoticeBoard? NoticesShown { get; private set; }

    public Task<string?> OpenFileAsync(string title, params FileFilter[] filters)
    {
        FileRequests.Add((title, filters));
        return Task.FromResult(OpenFileResults.Count > 0 ? OpenFileResults.Dequeue() : null);
    }

    public Task<IReadOnlyList<string>> OpenFilesAsync(string title, params FileFilter[] filters)
    {
        FileRequests.Add((title, filters));
        return Task.FromResult(OpenFilesResults.Count > 0 ? OpenFilesResults.Dequeue() : (IReadOnlyList<string>)[]);
    }

    public Task<string?> SaveFileAsync(string title, string suggestedName, params FileFilter[] filters)
    {
        FileRequests.Add((title, filters));
        SaveSuggestions.Add(suggestedName);
        return Task.FromResult(SaveFileResults.Count > 0 ? SaveFileResults.Dequeue() : null);
    }

    public Task ShowMessageAsync(string title, string message)
    {
        Messages.Add((title, message));
        return Task.CompletedTask;
    }

    public Task<bool> ConfirmAsync(string title, string message, string confirmText = "OK", string? cancelText = null)
    {
        Confirms.Add((title, message, confirmText));
        if (ConfirmResults.Count == 0)
        {
            throw new InvalidOperationException($"Unexpected question: {title}: {message}");
        }

        return Task.FromResult(ConfirmResults.Dequeue());
    }

    /// <summary>Answers to "save the changes?"; without one, <see cref="ConfirmResults"/> says whether they can be lost.</summary>
    public Queue<UnsavedChoice> SaveChoices { get; } = new();

    /// <summary>The names typed when asked for one; null is Cancel, and so is nothing left.</summary>
    public Queue<string?> Names { get; } = new();

    /// <summary>What was asked: the name to start from, and the line of explanation.</summary>
    public List<(string Name, string? Hint)> NameQuestions { get; } = [];

    public Task<string?> AskNameAsync(string title, string label, string name, string? hint = null)
    {
        NameQuestions.Add((name, hint));
        return Task.FromResult(Names.TryDequeue(out var answer) ? answer : null);
    }

    public async Task<UnsavedChoice> AskToSaveAsync(string title, string message)
    {
        if (SaveChoices.TryDequeue(out var choice))
        {
            Confirms.Add((title, message, choice.ToString()));
            return choice;
        }

        return await ConfirmAsync(title, message) ? UnsavedChoice.Discard : UnsavedChoice.Cancel;
    }

    public Task<Song?> EditSongAsync(Song song)
    {
        EditedSongs.Add(song);
        return Task.FromResult(EditSong(song));
    }

    public Task<ScheduleSongEdit?> EditScheduleSongAsync(Song song, bool isInLibrary)
    {
        EditedSongs.Add(song);
        ScheduleSongsInLibrary.Add(isInLibrary);
        return Task.FromResult(EditSong(song) is { } edited ? new ScheduleSongEdit(edited, EditInLibrary) : null);
    }

    public Task<bool> ShowOptionsAsync() => Task.FromResult(Options());

    public Task ShowQueleaImportAsync()
    {
        QueleaImports++;
        return Task.CompletedTask;
    }

    /// <summary>The background the last announcement editor was opened with.</summary>
    public (string? Path, string? Name) AnnouncementBackground { get; private set; }

    /// <summary>The title line and link the last announcement editor was opened with.</summary>
    public (string? Heading, string? Link) AnnouncementExtras { get; private set; }

    /// <summary>The seconds per slide and the repeat the last announcement editor was opened with.</summary>
    public (int Seconds, bool Loop) AnnouncementTiming { get; private set; }

    public Task<AnnouncementViewModel?> EditAnnouncementAsync(string title, string text, string? backgroundPath = null, string? backgroundName = null, string? heading = null, string? link = null, int seconds = 0, bool startAgain = false)
    {
        AnnouncementBackground = (backgroundPath, backgroundName);
        AnnouncementExtras = (heading, link);
        AnnouncementTiming = (seconds, startAgain);
        return Task.FromResult(EditAnnouncement(title, text));
    }

    public Task<CountdownViewModel?> EditCountdownAsync(string title, CountdownSpec spec) => Task.FromResult(EditCountdown(title, spec));

    public QuestionsViewModel? QuestionsShown { get; private set; }

    public Task ShowQuestionsAsync(QuestionsViewModel questions)
    {
        QuestionsShown = questions;
        return Task.CompletedTask;
    }

    /// <summary>What is done in the slide editor; null is Cancel.</summary>
    public Action<DesignViewModel>? DesignEdit { get; set; }

    public Task<DesignViewModel?> EditDesignAsync(string title, IReadOnlyList<DesignPage> pages, Core.Themes.Theme theme, int seconds, bool startAgain)
    {
        var editor = new DesignViewModel(title, pages, theme, seconds, startAgain);
        DesignEdit?.Invoke(editor);
        return Task.FromResult(DesignEdit is null ? null : editor);
    }

    /// <summary>What is filled in for a web page or stream; null is Cancel.</summary>
    public Action<WebItemViewModel>? WebEdit { get; set; }

    public Task<WebItemViewModel?> EditWebAsync(string title, string address)
    {
        var editor = new WebItemViewModel(title, address);
        WebEdit?.Invoke(editor);
        return Task.FromResult(WebEdit is null ? null : editor);
    }

    public Task ShowNoticesAsync(NoticeBoard board)
    {
        NoticesShown = board;
        return Task.CompletedTask;
    }

    public Task<int> ShowSongImportAsync() => Task.FromResult(SongImportResult);

    public int SongUsageShown { get; private set; }

    /// <summary>What the templates window does when shown: null is Cancel; otherwise it runs and its answer is returned.</summary>
    public Func<TemplatesViewModel, Task<bool>>? TemplatePick { get; set; }

    public Task<bool> ShowTemplatesAsync(TemplatesViewModel templates) => TemplatePick is { } pick ? pick(templates) : Task.FromResult(false);

    /// <summary>What the plan picker does when shown: null is Cancel; otherwise it is run on the picker, which is returned.</summary>
    public Func<PlanPickerViewModel, Task>? PlanPick { get; set; }

    public async Task<PlanPickerViewModel?> ChoosePlanAsync(Cantibeam.Import.Songs.PlanningCenterPlans client, string applicationId, bool sending = false)
    {
        if (PlanPick is not { } pick)
        {
            return null;
        }

        var vm = new PlanPickerViewModel(client, applicationId, sending);
        await pick(vm);
        return vm;
    }

    /// <summary>What is changed in the item actions editor; null is Cancel.</summary>
    public Action<ItemActionsViewModel>? ItemActionsEdit { get; set; }

    public Task<ItemActionsViewModel?> EditItemActionsAsync(ItemActionsViewModel editor)
    {
        ItemActionsEdit?.Invoke(editor);
        return Task.FromResult(ItemActionsEdit is null ? null : editor);
    }

    /// <summary>What the slideshow editor returns: null is Cancel; the values are applied to the shown editor.</summary>
    public Action<SlideshowViewModel>? SlideshowEdit { get; set; }

    public Task<SlideshowViewModel?> EditSlideshowAsync(string title, int seconds, bool startAgain, bool slides = false, PresentationItem? presentation = null)
    {
        if (SlideshowEdit is not { } edit)
        {
            return Task.FromResult<SlideshowViewModel?>(null);
        }

        var vm = new SlideshowViewModel(title, seconds, startAgain, slides, presentation);
        edit(vm);
        return Task.FromResult<SlideshowViewModel?>(vm);
    }

    public int DuplicatesShown { get; private set; }

    public Task ShowDuplicatesAsync()
    {
        DuplicatesShown++;
        return Task.CompletedTask;
    }

    /// <summary>What the song suggestions were opened with: the AI service, and how a song gets into the schedule.</summary>
    public List<(Cantibeam.Core.Settings.AiConfig Ai, Action<Song> Add)> SongSuggestionsShown { get; } = [];

    public Task ShowSongSuggestionsAsync(Cantibeam.Core.Settings.AiConfig ai, Action<Song> add)
    {
        SongSuggestionsShown.Add((ai, add));
        return Task.CompletedTask;
    }

    public int SongDetailsShown { get; private set; }

    public Task ShowSongDetailsAsync()
    {
        SongDetailsShown++;
        return Task.CompletedTask;
    }

    public Task ShowSongUsageAsync()
    {
        SongUsageShown++;
        return Task.CompletedTask;
    }

    /// <summary>What the pre-service check found when it was shown; <see cref="ServiceCheckChoice"/> picks the item to go to.</summary>
    public IReadOnlyList<CheckFinding>? ServiceCheckFindings { get; private set; }

    public Func<IReadOnlyList<CheckFinding>, ScheduleItem?> ServiceCheckChoice { get; set; } = _ => null;

    public async Task<ScheduleItem?> ShowServiceCheckAsync(Func<Task<IReadOnlyList<CheckFinding>>> check)
    {
        ServiceCheckFindings = await check();
        return ServiceCheckChoice(ServiceCheckFindings);
    }

    /// <summary>The rehearsal last shown; <see cref="Rehearse"/> goes through it as a test wishes.</summary>
    public RehearsalViewModel? Rehearsal { get; private set; }

    public Func<RehearsalViewModel, Task<ScheduleItem?>> Rehearse { get; set; } = _ => Task.FromResult<ScheduleItem?>(null);

    public Task<ScheduleItem?> ShowRehearsalAsync(RehearsalViewModel rehearsal)
    {
        Rehearsal = rehearsal;
        return Rehearse(rehearsal);
    }

    public Task ShowThemesAsync()
    {
        ThemesShown++;
        return Task.CompletedTask;
    }

    public Task<SongSheetViewModel?> ShowSongSheetOptionsAsync(IReadOnlyList<Song> songs) => Task.FromResult(SongSheet(songs));

    public async Task<T?> RunWithProgressAsync<T>(string title, string firstStep, Func<Action<string>, CancellationToken, Task<T>> work)
        where T : class
    {
        ProgressSteps.Add(firstStep);
        using var cancel = new CancellationTokenSource();
        if (StopProgress)
        {
            await cancel.CancelAsync();
        }

        try
        {
            return await work(step => { lock (ProgressSteps) { ProgressSteps.Add(step); } }, cancel.Token);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>What the progress bar windows showed: the text and how far (0 to 1, null when unknown).</summary>
    public List<(string Text, double? Fraction)> ProgressBar { get; } = [];

    public async Task<T?> RunWithProgressBarAsync<T>(string title, string text, Func<Action<string, double?>, CancellationToken, Task<T>> work)
        where T : class
    {
        ProgressBar.Add((text, null));
        using var cancel = new CancellationTokenSource();
        if (StopProgress)
        {
            await cancel.CancelAsync();
        }

        try
        {
            return await work((line, fraction) => { lock (ProgressBar) { ProgressBar.Add((line, fraction)); } }, cancel.Token);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>Plays the browser: gets the address the app wanted to open.</summary>
    public Func<Uri, Task> OpenWebPage { get; set; } = _ => throw new InvalidOperationException("No browser in tests.");

    public Task OpenWebPageAsync(Uri address) => OpenWebPage(address);

    /// <summary>Plays the user in the Portal window.</summary>
    public Func<PortalViewModel, Task> Portal { get; set; } = _ => Task.CompletedTask;

    public int PortalShown { get; private set; }

    public async Task ShowPortalAsync(PortalViewModel portal)
    {
        PortalShown++;
        await Portal(portal);
    }

    public Task OpenExternallyAsync(string path)
    {
        OpenedExternally.Add(path);
        return Task.CompletedTask;
    }

    public List<Core.Reports.ReportKind> ReportsShown { get; } = [];

    public Task ShowReportsAsync(Core.Reports.ReportKind kind)
    {
        ReportsShown.Add(kind);
        return Task.CompletedTask;
    }

    /// <summary>The backups listed when restoring was asked; <see cref="RestoreChoice"/> picks one.</summary>
    public IReadOnlyList<Core.Storage.BackupFile>? BackupsShown { get; private set; }

    public Func<IReadOnlyList<Core.Storage.BackupFile>, string?> RestoreChoice { get; set; } = _ => null;

    public Task<string?> ShowRestoreBackupAsync(IReadOnlyList<Core.Storage.BackupFile> backups, string folder)
    {
        BackupsShown = backups;
        return Task.FromResult(RestoreChoice(backups));
    }

    /// <summary>Whether a restart is allowed (the user may choose to keep an unsaved schedule open).</summary>
    public bool RestartResult { get; set; } = true;

    public int Restarts { get; private set; }

    public Task<bool> RestartAsync()
    {
        Restarts++;
        return Task.FromResult(RestartResult);
    }
}

/// <summary>A projector that opens and closes on request.</summary>
internal sealed class FakeProjector : IProjectorHost
{
    public bool IsProjectorOpen { get; private set; }

    public int Shown { get; private set; }

    public int Hidden { get; private set; }

    public int ScreenSettingsApplied { get; private set; }

    public IReadOnlyList<Core.Settings.ScreenInfo> Screens { get; set; } = [new("Laptop", 1920, 1080, true), new("Projector", 1280, 800, false)];

    public int? MainWindowScreen { get; set; } = 0;

    public string? NdiProblem { get; set; }

    public void ShowProjector()
    {
        Shown++;
        IsProjectorOpen = true;
    }

    public void HideProjector()
    {
        Hidden++;
        IsProjectorOpen = false;
    }

    public void ApplyScreenSettings() => ScreenSettingsApplied++;
}

/// <summary>A Stream Deck that keeps the pictures it is sent, and whose keys a test presses.</summary>
internal sealed class FakeStreamDeck(Cantibeam.App.Services.StreamDeck.StreamDeckModel? model = null) : Cantibeam.App.Services.StreamDeck.IStreamDeckDevice
{
    public Cantibeam.App.Services.StreamDeck.StreamDeckModel Model { get; } = model ?? Cantibeam.App.Services.StreamDeck.StreamDeckModel.Supported[0];

    public event Action<int>? KeyPressed;

    public event Action? Disconnected;

    public Dictionary<int, byte[]> Images { get; } = [];

    public int ImagesSent { get; private set; }

    public int Brightness { get; private set; }

    public bool Disposed { get; private set; }

    public void SetBrightness(int percent) => Brightness = percent;

    public void SetKeyImage(int key, byte[] jpeg)
    {
        Images[key] = jpeg;
        ImagesSent++;
    }

    public void Press(int key) => KeyPressed?.Invoke(key);

    public void Unplug() => Disconnected?.Invoke();

    public void Dispose() => Disposed = true;
}

/// <summary>Hands out the Stream Decks a test puts in, one each time one is looked for.</summary>
internal sealed class FakeStreamDeckFinder : Cantibeam.App.Services.StreamDeck.IStreamDeckFinder
{
    public Queue<FakeStreamDeck> Plugged { get; } = new();

    public int Searches { get; private set; }

    public Cantibeam.App.Services.StreamDeck.IStreamDeckDevice? Open()
    {
        Searches++;
        return Plugged.TryDequeue(out var deck) ? deck : null;
    }
}

/// <summary>Keeps the signals the app sends; <see cref="Problem"/> makes them fail.</summary>
internal sealed class FakeSignals : Cantibeam.App.Services.ISignalSender
{
    public List<string> Sent { get; } = [];

    public string? Problem { get; set; }

    public Task<string?> SendAsync(Core.Settings.Signal signal)
    {
        Sent.Add(signal.Name);
        return Task.FromResult(Problem);
    }
}

/// <summary>MIDI inputs for tests: one device whose messages the test sends.</summary>
internal sealed class FakeMidiInputs : Cantibeam.App.Services.Midi.IMidiInputs
{
    public List<string> Devices { get; } = ["Pad"];

    public Action<int, int, int>? Send { get; private set; }

    public string? Opened { get; private set; }

    public IReadOnlyList<string> Names() => Devices;

    public Cantibeam.App.Services.Midi.IMidiInput? Open(string? name, Action<int, int, int> message)
    {
        var found = string.IsNullOrEmpty(name) ? Devices.FirstOrDefault() : Devices.FirstOrDefault(d => d == name);
        if (found is null)
        {
            return null;
        }

        Opened = found;
        Send = message;
        return new Input(found, this);
    }

    private sealed class Input(string name, FakeMidiInputs owner) : Cantibeam.App.Services.Midi.IMidiInput
    {
        public string Name => name;

        public void Dispose()
        {
            owner.Send = null;
            owner.Opened = null;
        }
    }
}

/// <summary>A recorder that writes nothing until a test does.</summary>
internal sealed class FakeRecorder : IServiceRecorder
{
    public (string Device, string File)? Started { get; private set; }

    public string? Refuses { get; set; }

    public int Stops { get; private set; }

    public event Action? Failed;

    public void Fail() => Failed?.Invoke();

    public void Start(string device, string file)
    {
        if (Refuses is { } reason)
        {
            throw new InvalidOperationException(reason);
        }

        Started = (device, file);
    }

    public Task StopAsync()
    {
        Stops++;
        return Task.CompletedTask;
    }

    public void Dispose()
    {
    }
}
