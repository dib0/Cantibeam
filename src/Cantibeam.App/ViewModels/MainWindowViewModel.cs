using System.Collections.ObjectModel;
using Avalonia.Threading;
using Cantibeam.App.Services;
using Cantibeam.Sync.Client;
using Cantibeam.Core.Lyrics;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;
using Cantibeam.Core.Themes;
using Cantibeam.Import.Quelea;
using Cantibeam.Mcp;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cantibeam.App.ViewModels;

public sealed partial class MainWindowViewModel : ViewModelBase, IDisposable
{
    private static readonly FileFilter ScheduleFilter = new(Loc.T("Cantibeam schedule"), "*" + ScheduleFile.Extension);
    private static readonly FileFilter QueleaScheduleFilter = new(Loc.T("Quelea schedule"), "*.qsch");
    private static readonly FileFilter ImageFilter = FilterFor(Loc.T("Images"), ScheduleItemKind.Image);
    private static readonly FileFilter HtmlFilter = new(Loc.T("Web page"), "*.html");
    private static readonly FileFilter VideoFilter = FilterFor(Loc.T("Videos"), ScheduleItemKind.Video);
    private static readonly FileFilter PresentationFilter = FilterFor(Loc.T("Presentations"), ScheduleItemKind.Presentation);
    private static readonly FileFilter AudioFilter = FilterFor(Loc.T("Audio"), ScheduleItemKind.Audio);

    private static FileFilter FilterFor(string name, ScheduleItemKind kind) => new(name, [.. ScheduleItemTypes.Of(kind).Extensions.Select(e => "*" + e)]);

    private readonly AppServices _services;
    private readonly IDialogService _dialogs;
    private readonly NetworkServers _network;
    private readonly AiWorkflows _ai;
    private readonly PortalConnection _portal;
    private readonly UpdateChecker _updates;
    private IProjectorHost? _projector;

    /// <summary>
    /// The main window: it puts the parts together and turns the user's commands into work for them. The open
    /// schedule is <see cref="Document"/>, what is on screen is <see cref="LiveControl"/>, the servers on the
    /// network are in <see cref="NetworkServers"/> and the AI service is used through <see cref="AiWorkflows"/>.
    /// They are made by <see cref="AppComposition"/>.
    /// </summary>
    public MainWindowViewModel(AppServices services, IDialogService dialogs, ScheduleDocument document, LiveController live, NetworkServers network, AiWorkflows ai, ProblemList problems, PortalConnection portal, UpdateChecker updates, ISignalSender signals, IServiceRecorder recorder)
    {
        _signals = signals;
        live.Finished += OnLiveFinished;
        _updates = updates;
        _portal = portal;
        PortalStatus = PortalViewModel.SyncLine(portal.Sync);
        portal.Sync.StatusChanged += OnPortalStatusChanged;
        portal.Sync.LibraryChanged += OnPortalLibraryChanged;
        _services = services;
        _dialogs = dialogs;
        Problems = problems;
        Document = document;
        LiveControl = live;
        Music = new MusicPlayer(services.Settings, services.SaveSettingsAsync);
        Music.Problem += message => ReportProblem(message);
        live.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LiveController.IsLiveMedia))
            {
                Music.Wait(LiveControl.IsLiveMedia || Live.CurrentSlide?.WebAddress is not null);
            }
        };
        ApplySoundSettings();
        Recording = new RecordingViewModel(services.Settings, services.SaveSettingsAsync, recorder, dialogs.PickFolderAsync);
        Recording.Problem += message => ReportProblem(message);
        Questions = new QuestionsViewModel(network.Questions, ShowQuestion, AddQuestionInvitation);
        Output2 = new Output2ViewModel(services.Settings, () => services.Themes, live);
        Stage = new StageDisplay(live);
        Shortcuts = new ShortcutMap(services.Settings);
        Stage.Start();
        // One microphone for everything that listens: the sermon is recorded and sent to the AI service once.
        _speech = new SharedMicrophone(new VlcAudioCapture(), TranscribeAsync);
        Captions = new LiveCaptions(_speech);
        Scripture = new ScriptureListener(_speech, () => Bible.SelectedBible, DetectScriptureAsync) { AskEvery = 3 };
        Singing = new SongFollower(_speech, (library, model) => new VoskWordRecognizer(library, model));
        Captions.Problem += message => StatusText = message;
        _network = network;
        _ai = ai;
        Library = new SongLibraryViewModel(services.Songs);
        ErrorHandling.Reported += OnErrorReported;
        _services.Bibles.Changed += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            Bible.SetBibles(_services.Bibles.All, _services.Settings.DefaultBible, _services.Settings.SecondBible, _services.Settings.MoreBibles));
        Document.Changed += (_, _) =>
        {
            _scheduleRevision++;
            OnScheduleChanged();
        };
        Document.Replaced += (_, _) => OnScheduleReplaced();
        Document.Edited += (_, item) =>
        {
            _scheduleRevision++;
            OnItemEdited(item);
        };
        Document.Recorded += (_, _) => _clearIsLatest = false;
        Document.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ScheduleDocument.CanUndo) or nameof(ScheduleDocument.CanRedo))
            {
                NotifyUndo();
            }
        };
        Document.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ScheduleDocument.Title))
            {
                OnPropertyChanged(nameof(WindowTitle));
            }
        };
        LiveControl.Problem += message =>
        {
            if (Live.Item is { } item && _missingFiles.Contains(item))
            {
                StatusText = item.Problem!; // Already in the list since the file was found missing.
                return;
            }

            Live.Item?.Problem = message;
            ReportProblem(message, Live.Item);
        };
        _network.Attach(RemoteState, ExecuteRemote, WriteScheduleForStandbyAsync);
        StartHealthLight();
        Library.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SongLibraryViewModel.SelectedSong))
            {
                AddSelectedSongCommand.NotifyCanExecuteChanged();
                EditSelectedSongCommand.NotifyCanExecuteChanged();
                DeleteSelectedSongCommand.NotifyCanExecuteChanged();
                PrintSelectedSongCommand.NotifyCanExecuteChanged();
            }
        };
        Bible.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BibleViewModel.Passage))
            {
                AddPassageCommand.NotifyCanExecuteChanged();
            }
        };
        Bible.PropertyChanged += (_, e) =>
        {
            // Remember the second translation for the next passages and the next start.
            if (e.PropertyName == nameof(BibleViewModel.SecondBible) && Bible.SecondBible is { } option && option.Bible?.Name != _services.Settings.SecondBible)
            {
                _services.Settings.SecondBible = option.Bible?.Name;
                SecondBibleSaved = SaveQuietlyAsync();
            }
            else if (e.PropertyName is nameof(BibleViewModel.ThirdBible) or nameof(BibleViewModel.FourthBible) && !Bible.MoreBibles.SequenceEqual(_services.Settings.MoreBibles))
            {
                _services.Settings.MoreBibles = [.. Bible.MoreBibles];
                SecondBibleSaved = SaveQuietlyAsync();
            }
        };
        Live.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(SlideDeckViewModel.Item) or nameof(SlideDeckViewModel.SelectedIndex))
            {
                FollowLiveSlide();
            }

            if (e.PropertyName == nameof(SlideDeckViewModel.Item))
            {
                RememberLivePlace();
                NextSlideCommand.NotifyCanExecuteChanged();
                PreviousSlideCommand.NotifyCanExecuteChanged();
                ClearLiveCommand.NotifyCanExecuteChanged();
                UndoClearLiveCommand.NotifyCanExecuteChanged();
                NotifyUndo();
            }
        };
    }

    public AppServices Services => _services;

    public SongLibraryViewModel Library { get; }

    public BibleViewModel Bible { get; } = new();

    /// <summary>What went wrong this session; items with a problem also show a badge.</summary>
    public ProblemList Problems { get; }

    /// <summary>Shows a problem in the status line and keeps it in the problems list.</summary>
    private void ReportProblem(string message, ScheduleItem? item = null)
    {
        StatusText = message;
        Problems.Report(message, item);
    }

    /// <summary>Selects the item a problem is about, so it can be looked at or fixed.</summary>
    [RelayCommand]
    private void ShowProblem(ProblemEntry? entry)
    {
        if (entry?.Item is { } item && ScheduleItems.Contains(item))
        {
            SelectedScheduleItem = item;
        }
    }

    /// <summary>The open schedule: its items, file and unsaved changes.</summary>
    public ScheduleDocument Document { get; }

    /// <summary>What is on the projector: live slides, black screen, logo, playback.</summary>
    public LiveController LiveControl { get; }

    /// <summary>Output 2: a second audience screen (or the NDI picture) with its own look.</summary>
    public Output2ViewModel Output2 { get; }

    /// <summary>The clock, timers and message on the stage view.</summary>
    public StageDisplay Stage { get; }

    /// <summary>The keyboard shortcuts, as set in Options.</summary>
    public ShortcutMap Shortcuts { get; }

    /// <summary>The command a keyboard shortcut runs, by action; null for an unknown action.</summary>
    public System.Windows.Input.ICommand? ShortcutCommand(string id) => id switch
    {
        "go-live" => GoLiveCommand,
        "next" => NextSlideCommand,
        "previous" => PreviousSlideCommand,
        "black" => ToggleBlackCommand,
        "hide" => ToggleHideTextCommand,
        "logo" => ToggleLogoCommand,
        "background" => ToggleHideBackgroundCommand,
        "notices" => ToggleHideNoticesCommand,
        "captions" => ToggleCaptionsCommand,
        "clear" => ClearLiveCommand,
        "projector" => ToggleProjectorCommand,
        "stopwatch" => Stage.ToggleStopwatchCommand,
        "transpose-up" => Stage.TransposeUpCommand,
        "transpose-down" => Stage.TransposeDownCommand,
        "check" => CheckServiceCommand,
        "print" => PrintSelectedSongCommand,
        "undo" => UndoCommand,
        "redo" => RedoCommand,
        "new-song" => NewSongCommand,
        "open" => OpenScheduleCommand,
        "save" => SaveScheduleCommand,
        "save-as" => SaveScheduleAsCommand,
        "next-item" or "previous-item" => new RelayCommand(() => RunCommand(new RemoteCommand(id))),
        _ => null,
    };

    public bool StageShowClock => _services.Settings.StageShowClock;

    /// <summary>The saving of the second translation choice (tests wait for it).</summary>
    public Task SecondBibleSaved { get; private set; } = Task.CompletedTask;

    // A choice that is only remembered: when the settings cannot be written now, it is written with the next save.
    private async Task SaveQuietlyAsync()
    {
        try
        {
            await _services.SaveSettingsAsync();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            System.Diagnostics.Debug.WriteLine($"The settings could not be saved: {e.Message}");
        }
    }

    public bool StageShowTimers => _services.Settings.StageShowTimers;

    /// <summary>What the stage view shows; see <see cref="Core.Settings.StageLayout"/>.</summary>
    public Core.Settings.StageLayout StageLayout => _services.Settings.StageLayout;

    /// <summary>Whether the stage view shows the lyrics; without them it shows a large clock and the timers.</summary>
    public bool StageShowLyrics => StageLayout != Core.Settings.StageLayout.ClockAndTimers;

    /// <summary>Whether the stage view shows the whole next slide rather than its first line.</summary>
    public bool StageShowWholeNext => StageLayout == Core.Settings.StageLayout.LyricsAndNext;

    /// <summary>Whether the stage view shows a small picture of the projector.</summary>
    public bool StageShowProjector => StageLayout == Core.Settings.StageLayout.LyricsAndProjector;

    /// <summary>How much larger than normal the stage view's text is: 1 to 2.</summary>
    public double StageTextScale => Core.Settings.StageText.Clamp(_services.Settings.StageTextPercent) / 100.0;

    public ObservableCollection<ScheduleItem> ScheduleItems => Document.Items;

    private Avalonia.Threading.DispatcherTimer? _goLiveTimer;

    /// <summary>The item that goes live by itself at a set time, and when; null when none is set.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasScheduledGoLive), nameof(ScheduledGoLiveText))]
    [NotifyCanExecuteChangedFor(nameof(CancelScheduledGoLiveCommand))]
    public partial ScheduledGoLive? ScheduledGoLive { get; private set; }

    public bool HasScheduledGoLive => ScheduledGoLive is not null;

    /// <summary>The time typed for <see cref="GoLiveAtCommand"/>, as hours and minutes.</summary>
    [ObservableProperty]
    public partial string GoLiveAtTime { get; set; } = string.Empty;

    /// <summary>What goes live when, in words.</summary>
    public string ScheduledGoLiveText => ScheduledGoLive is { } s
        ? Loc.F("“{0}” goes live at {1}", s.Item.Title, s.At.ToString("HH:mm", System.Globalization.CultureInfo.CurrentCulture))
        : string.Empty;

    /// <summary>Reads a time of day such as 9:45, 09.45 or 0945.</summary>
    public static TimeOnly? ParseTimeOfDay(string? text)
    {
        var t = (text ?? string.Empty).Trim().Replace('.', ':');
        if (t.Length is 3 or 4 && t.All(char.IsAsciiDigit))
        {
            t = t[..^2] + ":" + t[^2..];
        }

        return TimeOnly.TryParseExact(t, ["H:mm", "HH:mm"], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var time) ? time : null;
    }

    /// <summary>Sets the selected schedule item to go live by itself at the typed time, today.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void GoLiveAt() => ScheduleGoLive(DateTime.Now);

    /// <summary>Sets the go-live time, as of <paramref name="now"/>; returns false with a status message when the time cannot be used.</summary>
    public bool ScheduleGoLive(DateTime now)
    {
        if (SelectedScheduleItem is not { } item)
        {
            return false;
        }

        if (ParseTimeOfDay(GoLiveAtTime) is not { } time)
        {
            StatusText = Loc.T("Type the time as hours and minutes, for example 9:45.");
            return false;
        }

        var at = now.Date + time.ToTimeSpan();
        if (at <= now)
        {
            StatusText = Loc.F("{0} has already passed today.", time.ToString("HH:mm", System.Globalization.CultureInfo.CurrentCulture));
            return false;
        }

        ScheduledGoLive = new ScheduledGoLive(item, at);
        StatusText = ScheduledGoLiveText;
        if (_goLiveTimer is null)
        {
            _goLiveTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _goLiveTimer.Tick += (_, _) => CheckScheduledGoLive(DateTime.Now);
        }

        _goLiveTimer.Start();
        return true;
    }

    /// <summary>Puts the scheduled item live once its time has come; drops it when it left the schedule.</summary>
    public void CheckScheduledGoLive(DateTime now)
    {
        if (ScheduledGoLive is not { } scheduled)
        {
            _goLiveTimer?.Stop();
            return;
        }

        if (!ScheduleItems.Contains(scheduled.Item))
        {
            CancelScheduledGoLive();
            return;
        }

        if (now >= scheduled.At)
        {
            ScheduledGoLive = null;
            _goLiveTimer?.Stop();
            SelectedScheduleItem = scheduled.Item;
            GoLive();
        }
    }

    [RelayCommand(CanExecute = nameof(HasScheduledGoLive))]
    private void CancelScheduledGoLive()
    {
        ScheduledGoLive = null;
        _goLiveTimer?.Stop();
    }

    public SlideDeckViewModel Preview { get; } = new();

    /// <summary>The live slides (the deck of <see cref="LiveControl"/>).</summary>
    public SlideDeckViewModel Live => LiveControl.Deck;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveFromScheduleCommand), nameof(MoveUpCommand), nameof(MoveDownCommand), nameof(GoLiveCommand), nameof(GoLiveAtCommand), nameof(EditScheduleItemCommand), nameof(EditItemActionsCommand), nameof(ToggleSheetMusicCommand), nameof(ChooseSheetMusicCommand), nameof(CopyItemCommand), nameof(RenameItemCommand), nameof(SaveAsStandardPresentationCommand))]
    [NotifyPropertyChangedFor(nameof(IsPresentationSelected))]
    [NotifyPropertyChangedFor(nameof(IsSheetMusicShown))]
    public partial ScheduleItem? SelectedScheduleItem { get; set; }

    public string? LogoPath => _services.Settings.LogoPath;

    public double LogoSizePercent => _services.Settings.LogoSizePercent;

    [ObservableProperty]
    public partial bool IsProjectorOpen { get; set; }

    /// <summary>
    /// The projector was turned off with its button, as while PowerPoint has the screen. Going live then changes the live
    /// picture without opening the projector over the other program; the button shows it again.
    /// </summary>
    [ObservableProperty]
    public partial bool IsProjectorOff { get; private set; }

    // Clear live was pressed while the projector was off. Nobody saw anything change, so it was most likely a stray
    // Esc meant for the other program: turning the projector on puts the picture back.
    private bool _clearedWhileOff;

    /// <summary>The height the operator gave the preview picture; 0 is the full width of its panel. Kept in the settings.</summary>
    public double PreviewPictureHeight
    {
        get => _services.Settings.PreviewPictureHeight;
        set
        {
            _services.Settings.PreviewPictureHeight = value;
            OnPropertyChanged();
        }
    }

    /// <summary>The height the operator gave the live picture.</summary>
    public double LivePictureHeight
    {
        get => _services.Settings.LivePictureHeight;
        set
        {
            _services.Settings.LivePictureHeight = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Whether the notes of a slide are open over the preview and live pictures, or only a small button for them.</summary>
    public bool ShowSlideNotes
    {
        get => _services.Settings.ShowSlideNotes;
        set
        {
            _services.Settings.ShowSlideNotes = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Whether a button above the live picture is shown.</summary>
    public bool ShowsLiveButton(string id) => !_services.Settings.HiddenLiveButtons.Contains(id);

    /// <summary>Where the notices scroll over the projector.</summary>
    public Core.Settings.NoticePosition NoticePosition => _services.Settings.NoticePosition;

    /// <summary>Notices scrolling over the projector.</summary>
    public NoticeBoard Notices { get; } = new();

    /// <summary>Starts, restarts or stops the MCP server for AI assistants to match the settings.</summary>
    public async Task ApplyMcpSettingsAsync()
    {
        if (await _network.ApplyMcpAsync() is { } problem)
        {
            ReportProblem(problem);
        }
    }

    /// <summary>Where phones and tablets can open the lyrics page and remote; empty when off.</summary>
    [ObservableProperty]
    public partial string RemoteStatus { get; private set; } = string.Empty;

    /// <summary>The lyrics and remote addresses, shown as QR codes when the status-bar address is clicked.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<PhoneLink> PhoneLinks { get; private set; } = [];

    /// <summary>The NDI source name while the projector picture is sent over NDI.</summary>
    [ObservableProperty]
    public partial string NdiStatus { get; set; } = string.Empty;

    /// <summary>Starts, restarts or stops the lyrics page and remote to match the settings.</summary>
    public async Task ApplyRemoteSettingsAsync()
    {
        var (addresses, problem) = await _network.ApplyRemoteAsync();
        RemoteStatus = addresses;
        PhoneLinks = _network.PhoneLinks;
        Questions.Address = _network.QuestionsAddress;
        if (problem is not null)
        {
            ReportProblem(problem);
        }
    }

    /// <summary>What the phones show: the live slides and the schedule.</summary>
    private object RemoteState()
    {
        var (translationNames, translationsPerSlide) = PhoneTranslations();
        return RemoteState(translationNames, translationsPerSlide);
    }

    private object RemoteState(IReadOnlyList<string> translationNames, IReadOnlyList<Dictionary<string, IEnumerable<string>>> translationsPerSlide) => new
    {
        title = Live.Item?.Title,
        index = Live.SelectedIndex,
        isBlack = LiveControl.IsBlack,
        isTextHidden = LiveControl.IsTextHidden,
        isLogoShown = LiveControl.IsLogoShown,
        isBackgroundHidden = LiveControl.IsBackgroundHidden,
        areNoticesHidden = LiveControl.AreNoticesHidden,
        areCaptionsOn = Captions.IsOn,
        liveItem = Live.Item is { } live ? ScheduleItems.IndexOf(live) : -1,
        scheduleRevision = _scheduleRevision,
        // A picture or a slide of a presentation, as long as the projector shows it too.
        picture = _network.OfferPicture(LiveControl.IsPictureCovered ? null : Live.CurrentSlide?.ImagePath),
        // The song's translations, for a phone that reads another one than the projector shows.
        translations = translationNames,
        slides = Live.Slides.Select((s, i) => new
        {
            label = s.Label,
            lines = s.Lines.Select(l => Core.Lyrics.InlineFormat.Strip(Core.Schedules.SlideFields.Expand(l, Stage.FieldValue))),
            chords = s.ChordLines.Select(Stage.TransposeChords),
            translation = s.TranslationLines.Concat(s.MoreColumns).Select(l => Core.Lyrics.InlineFormat.Strip(Core.Schedules.SlideFields.Expand(l, Stage.FieldValue))),
            translations = i < translationsPerSlide.Count ? translationsPerSlide[i] : null,
        }),
        schedule = ScheduleItems.Select(i => new { title = i.Title, kind = KindName(i.Kind) }),

        // For the stage view page: the timers count on the phone from these start times (UTC).
        stage = new
        {
            message = Stage.Message,
            showClock = StageShowClock,
            showTimers = StageShowTimers,
            layout = Core.Settings.StageText.Key(StageLayout),
            textPercent = Core.Settings.StageText.Clamp(_services.Settings.StageTextPercent),
            itemStartedAt = Stage.ItemStartedAt?.ToUniversalTime(),
            serviceStartedAt = Stage.ServiceStartedAt?.ToUniversalTime(),
            stopwatch = Stage.Stopwatch,
            isStopwatchRunning = Stage.IsStopwatchRunning,
            transpose = Stage.Transpose,
        },
    };

    private static string KindName(ScheduleItemKind kind) => ScheduleItemTypes.Of(kind).DisplayName();

    /// <summary>Runs a command from the remote control, the control API or a Stream Deck key.</summary>
    public void RunCommand(RemoteCommand command) => ExecuteRemote(command);

    /// <summary>The Stream Deck in use, or why none is; empty when it is not used.</summary>
    [ObservableProperty]
    public partial string StreamDeckStatus { get; set; } = string.Empty;

    /// <summary>The MIDI input in use, or why none is; empty when MIDI is not used.</summary>
    [ObservableProperty]
    public partial string MidiStatus { get; set; } = string.Empty;

    /// <summary>Options were closed with OK and the new settings applied.</summary>
    public event EventHandler? SettingsApplied;

    private void ExecuteRemote(RemoteCommand command)
    {
        switch (command.Action)
        {
            case "next" when IsLive():
                NextSlide();
                break;
            case "previous" when IsLive():
                PreviousSlide();
                break;
            case "black":
                ToggleBlack();
                break;
            case "hide":
                ToggleHideText();
                break;
            case "background":
                ToggleHideBackground();
                break;
            case "notices":
                ToggleHideNotices();
                break;
            case "captions":
                ToggleCaptions();
                break;
            case "logo" when HasLogo():
                LiveControl.IsLogoShown = !LiveControl.IsLogoShown;
                break;
            case "clear" when IsLive():
                ClearLive();
                break;
            case "slide" when command.Index >= 0 && command.Index < Live.Slides.Count:
                Live.SelectedIndex = command.Index;
                break;
            case "item" when command.Index >= 0 && command.Index < ScheduleItems.Count:
                SelectedScheduleItem = ScheduleItems[command.Index];
                GoLive();
                break;
            case "next-item" or "previous-item":
                GoToNeighbourItem(command.Action == "next-item" ? 1 : -1);
                break;
            case "section" when IsLive():
                JumpToSection(command.Text);
                break;
            case "message" when !string.IsNullOrWhiteSpace(command.Text):
                Stage.MessageDraft = command.Text;
                Stage.SendMessageCommand.Execute(null);
                break;
            case "stopwatch":
                Stage.ToggleStopwatchCommand.Execute(null);
                break;
            case "stopwatch-reset":
                Stage.ResetStopwatchCommand.Execute(null);
                break;
            case "stopwatch-restart":
                Stage.RestartStopwatch();
                break;
            case "music":
                Music.ToggleCommand.Execute(null);
                break;
            case "music-play" when !string.IsNullOrWhiteSpace(command.Text):
                Music.Play(command.Text.Trim());
                break;
            case "music-stop":
                Music.Stop();
                break;
            case "music-next":
                Music.NextCommand.Execute(null);
                break;
            case "signal" when !string.IsNullOrWhiteSpace(command.Text):
                SendSignal(command.Text.Trim());
                break;
            case "transpose-up":
                Stage.TransposeUpCommand.Execute(null);
                break;
            case "transpose-down":
                Stage.TransposeDownCommand.Execute(null);
                break;
            case "transpose-reset":
                Stage.ResetTransposeCommand.Execute(null);
                break;
            case "clear-message":
                Stage.ClearMessageCommand.Execute(null);
                break;
        }
    }

    // Where the live item is in the schedule, kept while it is there: when it is removed while live, the next item is
    // the one that took its place (not the first of the schedule).
    private int _livePlace = -1;

    private void RememberLivePlace()
    {
        if (Live.Item is { } live && ScheduleItems.IndexOf(live) is var place and >= 0)
        {
            _livePlace = place;
        }
        else if (Live.Item is null)
        {
            _livePlace = -1;
        }
    }

    /// <summary>
    /// Puts the item after (or before) the live one live; with nothing live, the first item. When the live item is no
    /// longer in the schedule, the next item is the one that took its place.
    /// </summary>
    private void GoToNeighbourItem(int step)
    {
        var index = Live.Item is not { } live ? 0
            : ScheduleItems.IndexOf(live) is var at and >= 0 ? at + step
            : _livePlace >= 0 ? _livePlace + Math.Min(step, 0)
            : 0;
        if (index >= 0 && index < ScheduleItems.Count)
        {
            SelectedScheduleItem = ScheduleItems[index];
            GoLive();
        }
    }

    [RelayCommand]
    private void PlayPause() => LiveControl.Playback.TogglePause();

    [RelayCommand]
    private void StopPlayback() => LiveControl.Playback.Stop();

    [ObservableProperty]
    public partial string StatusText { get; set; } = Loc.T("Starting...");

    public string WindowTitle => Document.Title;

    public int FadeMilliseconds => _services.Settings.FadeMilliseconds;

    public double MinFontSize => _services.Settings.MinFontSize;

    public double MaxFontSize => _services.Settings.MaxFontSize;

    public bool StageShowChords => _services.Settings.StageShowChords;

    public void AttachProjector(IProjectorHost projector) => _projector = projector;

    public async Task InitialiseAsync()
    {
        await Library.RefreshAsync();
        var count = await _services.Songs.CountAsync();
        StatusText = count == 1 ? Loc.T("1 song. Loading Bibles...") : Loc.F("{0} songs. Loading Bibles...", count);
        var errors = await _services.LoadBiblesAsync();
        Bible.SetBibles(_services.Bibles.All, _services.Settings.DefaultBible, _services.Settings.SecondBible, _services.Settings.MoreBibles);
        StatusText = Loc.F("Songs: {0}, Bibles: {1}", count, _services.Bibles.Bibles.Count) + (errors.Count > 0 ? " " + Loc.F("(Bible files that could not be read: {0})", errors.Count) : string.Empty);
        if (_services.SettingsStore.UnreadSettings is { Count: > 0 } unread)
        {
            Problems.Report(unread[0] == "*"
                ? Loc.T("The settings file could not be read, so all settings are back to their defaults. The old file is kept as settings.json.broken.")
                : Loc.F("Some settings could not be read and are back to their defaults: {0}. The old file is kept as settings.json.broken.", string.Join(", ", unread)));
        }

        await ApplyRemoteSettingsAsync();
        await ApplyMcpSettingsAsync();
        await ApplyUsageRetentionAsync();
        await ApplyStandbySettingsAsync();

        if (_services.Restored is { } restored)
        {
            if (!restored.Succeeded)
            {
                ReportProblem(restored.Message);
            }

            await _dialogs.ShowMessageAsync(Loc.T("Restore backup"), restored.Message);
        }

        if (_services.DatabaseRepaired is { } repaired)
        {
            ReportProblem(repaired.Message);
            await _dialogs.ShowMessageAsync(Loc.T("Song library"), repaired.Message);
        }

        // After loading, so the status line it leaves is not overwritten and restored Bible items find their Bible.
        await OfferRecoveryAsync();

        if (count == 0 && !_services.Settings.QueleaImportOffered && QueleaInstallation.Discover().Count > 0)
        {
            _services.Settings.QueleaImportOffered = true;
            await _services.SaveSettingsAsync();
            if (await _dialogs.ConfirmAsync(Loc.T("Quelea found"), Loc.T("A Quelea installation was found on this computer. Import its songs, themes, Bibles and settings now?"), Loc.T("Import")))
            {
                await ImportQueleaAsync();
            }
        }

        await StartPortalAsync();

        // In the background, once the start is over: the service can begin while the backup is written. Not
        // straight after a restore, which would only push an older backup out.
        // Nor after the song database was replaced: an empty or older library must not push out the good backups.
        StartupBackup = _services.Restored is { Succeeded: true } || _services.DatabaseRepaired is not null ? Task.CompletedTask : MakeStartupBackupAsync(count);
    }

    partial void OnSelectedScheduleItemChanged(ScheduleItem? value) => RefreshPreview();

    private void RefreshPreview(int index = 0)
    {
        var item = SelectedScheduleItem;
        Preview.Load(item, item?.BuildSlides(SlideOptions()) ?? [], ThemeFor(item), index);
        RefreshTranslationOptions(item as SongItem);
        RefreshVerses(item as SongItem);
    }

    // ---- Verses to sing ----

    /// <summary>Whether the selected item is a song, whose verses can be chosen.</summary>
    [ObservableProperty]
    public partial bool CanChooseVerses { get; private set; }

    /// <summary>The verses of the selected song to sing in this service, such as "1, 3, 5"; empty for the whole song.</summary>
    [ObservableProperty]
    public partial string SongVerses { get; set; } = string.Empty;

    /// <summary>The verse numbers the selected song has.</summary>
    [ObservableProperty]
    public partial string VersesHint { get; private set; } = string.Empty;

    private void RefreshVerses(SongItem? song)
    {
        CanChooseVerses = song is not null;
        SongVerses = song?.Verses ?? string.Empty;
        VersesHint = song is null ? string.Empty
            : Loc.F("Leave empty for the whole song. This song has verses {0}.", VerseSelection.Format(VerseSelection.Available(song.Song.GetSectionsInSequence())));
    }

    /// <summary>
    /// Sings only <paramref name="verses"/> ("1, 3, 5") of the selected song in this service, as a change Undo can take
    /// back; empty sings the whole song. The song in the library is not changed.
    /// </summary>
    [RelayCommand]
    private void ChooseVerses(string? verses)
    {
        if (SelectedScheduleItem is not SongItem song)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(verses) && VerseSelection.Parse(verses) is null)
        {
            StatusText = Loc.T("Write the verses as numbers, such as 1, 3, 5 or 1-3.");
            SongVerses = song.Verses ?? string.Empty;
            return;
        }

        var wanted = string.IsNullOrWhiteSpace(verses) ? null : VerseSelection.Format(VerseSelection.Parse(verses)!);
        if (string.Equals(song.Verses, wanted, StringComparison.Ordinal))
        {
            SongVerses = wanted ?? string.Empty;
            return;
        }

        var old = song.Verses;
        Document.Edit(song, () => song.Verses = old, () => song.Verses = wanted);
        RefreshPreview();
        StatusText = wanted is null ? Loc.F("All verses of “{0}” are sung.", song.Song.Title) : Loc.F("Verses {1} of “{0}” are sung.", song.Song.Title, wanted);
    }

    // ---- Song translations ----

    /// <summary>The translations of the selected song to choose from, "No translation" first; empty for other items.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTranslationOptions))]
    public partial IReadOnlyList<TranslationOption> TranslationOptions { get; private set; } = [];

    /// <summary>Whether the selected song has a translation to show.</summary>
    public bool HasTranslationOptions => TranslationOptions.Count > 1;

    /// <summary>The translation shown under the selected song's lyrics; choosing one changes the song in the schedule.</summary>
    [ObservableProperty]
    public partial TranslationOption? SelectedTranslationOption { get; set; }

    private bool _loadingTranslations;

    partial void OnSelectedTranslationOptionChanged(TranslationOption? value)
    {
        if (!_loadingTranslations && value is not null)
        {
            ChooseTranslation(value.Name);
        }
    }

    /// <summary>Shows the translation <paramref name="name"/> (null for none) under the lyrics of the selected song, as a change Undo can take back.</summary>
    [RelayCommand]
    private void ChooseTranslation(string? name)
    {
        if (SelectedScheduleItem is not SongItem song || string.Equals(ShownTranslation(song), name, StringComparison.Ordinal))
        {
            return;
        }

        if (name is not null && !song.Song.Translations.ContainsKey(name))
        {
            return;
        }

        var old = song.Translation;
        Document.Edit(song, () => song.Translation = old, () => song.Translation = name);
        StatusText = name is null ? Loc.F("“{0}” is shown without a translation.", song.Title) : Loc.F("“{0}” is shown with the translation {1}.", song.Title, name);
    }

    /// <summary>The translation the song item shows, or null when it shows none (or one the song no longer has).</summary>
    private static string? ShownTranslation(SongItem song) =>
        !string.IsNullOrEmpty(song.Translation) && song.Song.Translations.ContainsKey(song.Translation) ? song.Translation : null;

    private void RefreshTranslationOptions(SongItem? song)
    {
        _loadingTranslations = true;
        try
        {
            if (song is null || song.Song.Translations.Count == 0)
            {
                TranslationOptions = [];
                SelectedTranslationOption = null;
                return;
            }

            List<TranslationOption> options = [new(null, Loc.T("No translation"))];
            options.AddRange(song.Song.Translations.Keys.Order(StringComparer.CurrentCultureIgnoreCase).Select(k => new TranslationOption(k, k)));
            TranslationOptions = options;
            var shown = ShownTranslation(song);
            SelectedTranslationOption = options.First(o => o.Name == shown);
        }
        finally
        {
            _loadingTranslations = false;
        }
    }

    private Core.Themes.Theme ThemeFor(ScheduleItem? item)
    {
        var theme = _services.ResolveTheme(item is BiblePassageItem, item?.ThemeName, (item as SongItem)?.Song.ThemeName);
        return item is TextItem text ? text.WithBackground(theme) : theme;
    }

    // ---- Library ----

    [RelayCommand(CanExecute = nameof(HasSongSelection))]
    private async Task AddSelectedSongAsync()
    {
        if (Library.SelectedSong is not { } summary || await _services.Songs.GetAsync(summary.Id) is not { } song)
        {
            return;
        }

        AddItem(new SongItem(song));
    }

    [RelayCommand]
    private async Task NewSongAsync()
    {
        var song = await _dialogs.EditSongAsync(new Song { Title = Library.SearchText.Trim() });
        if (song is not null)
        {
            await _services.Songs.SaveAsync(song);
            StatusText = Loc.F("Saved “{0}”.", song.Title);
        }
    }

    [RelayCommand(CanExecute = nameof(HasSongSelection))]
    private async Task EditSelectedSongAsync()
    {
        if (Library.SelectedSong is not { } summary || await _services.Songs.GetAsync(summary.Id) is not { } song)
        {
            return;
        }

        await EditSongAsync(song);
    }

    [RelayCommand(CanExecute = nameof(IsEditableSelected))]
    private async Task EditScheduleItemAsync()
    {
        switch (SelectedScheduleItem)
        {
            case SongItem song:
                await EditScheduleSongAsync(song);
                break;
            case TextItem text when await _dialogs.EditAnnouncementAsync(text.Title, text.Text, text.BackgroundPath, text.BackgroundName, text.Heading, text.Link, text.AdvanceSeconds, text.Loop) is { } edited:
            {
                var before = (text.Name, text.Text, text.BackgroundPath, text.BackgroundName, text.Heading, text.Link, text.AdvanceSeconds, text.Loop);
                var after = (string.IsNullOrWhiteSpace(edited.Title) ? Loc.T("Announcement") : edited.Title.Trim(), edited.Text, edited.BackgroundPath, edited.BackgroundName, NullIfBlank(edited.Heading), NullIfBlank(edited.Link), edited.Timing.Seconds, edited.Timing.Loop);
                Document.Edit(
                    text,
                    () => (text.Name, text.Text, text.BackgroundPath, text.BackgroundName, text.Heading, text.Link, text.AdvanceSeconds, text.Loop) = before,
                    () => (text.Name, text.Text, text.BackgroundPath, text.BackgroundName, text.Heading, text.Link, text.AdvanceSeconds, text.Loop) = after);
                break;
            }

            case ImageGroupItem group when await _dialogs.EditSlideshowAsync(group.Title, group.AdvanceSeconds, group.Loop) is { } edited:
            {
                var before = (group.Name, group.AdvanceSeconds, group.Loop);
                var after = (string.IsNullOrWhiteSpace(edited.Title) ? group.Name : edited.Title.Trim(), edited.Seconds, edited.Loop);
                Document.Edit(group, () => (group.Name, group.AdvanceSeconds, group.Loop) = before, () => (group.Name, group.AdvanceSeconds, group.Loop) = after);
                break;
            }

            case PresentationItem presentation when await _dialogs.EditSlideshowAsync(presentation.Title, presentation.AdvanceSeconds, presentation.Loop, slides: true, presentation) is { } edited:
            {
                var before = (presentation.AdvanceSeconds, presentation.Loop, presentation.SlideNumbers);
                var after = (edited.Seconds, edited.Loop, edited.ChosenSlides);
                Document.Edit(presentation,
                    () => (presentation.AdvanceSeconds, presentation.Loop, presentation.SlideNumbers) = before,
                    () => (presentation.AdvanceSeconds, presentation.Loop, presentation.SlideNumbers) = after);
                break;
            }

            case WebItem web when await _dialogs.EditWebAsync(web.Name, web.Address) is { } edited:
            {
                var before = (web.Name, web.Address);
                var after = (edited.ResolvedTitle, edited.CleanAddress!);
                Document.Edit(web, () => (web.Name, web.Address) = before, () => (web.Name, web.Address) = after);
                break;
            }

            case DesignItem design when await _dialogs.EditDesignAsync(design.Name, design.Pages, ThemeFor(design), design.AdvanceSeconds, design.Loop) is { } edited:
            {
                var before = (design.Name, design.Pages, design.AdvanceSeconds, design.Loop);
                var after = (edited.ResolvedTitle, edited.Pages, edited.Timing.Seconds, edited.Timing.Loop);
                Document.Edit(design, () => (design.Name, design.Pages, design.AdvanceSeconds, design.Loop) = before, () => (design.Name, design.Pages, design.AdvanceSeconds, design.Loop) = after);
                break;
            }

            case CountdownItem countdown when await _dialogs.EditCountdownAsync(countdown.Title, countdown.Spec) is { } edited:
            {
                var (oldName, oldSpec) = (countdown.Name, countdown.Spec);
                var (newName, newSpec) = (edited.ResolvedTitle, edited.ToSpec());
                Document.Edit(countdown, () => (countdown.Name, countdown.Spec) = (oldName, oldSpec), () => (countdown.Name, countdown.Spec) = (newName, newSpec));
                break;
            }
        }
    }

    private bool IsEditableSelected() => SelectedScheduleItem is SongItem or TextItem or CountdownItem or ImageGroupItem or PresentationItem or WebItem or DesignItem;

    /// <summary>Shows an edit in the schedule list, the preview and, when it is live, on screen.</summary>
    private void OnItemEdited(ScheduleItem item)
    {
        var index = ScheduleItems.IndexOf(item);
        if (index >= 0)
        {
            // Replace in place so the list shows the new title.
            ScheduleItems[index] = item;
            SelectedScheduleItem = item;
        }

        // An announcement's background may have changed, or come back with an Undo.
        CheckFiles([item]);
        RefreshPreview(Preview.SelectedIndex);
        if (ReferenceEquals(Live.Item, item))
        {
            var slides = item.BuildSlides(SlideOptions());

            // The live slide of a presentation stays on screen, whatever its number is now.
            var current = item is PresentationItem && Live.CurrentSlide?.ImagePath is { } picture ? IndexOfPicture(slides, picture) : Live.SelectedIndex;
            if (current >= 0)
            {
                LiveControl.Reload(item, slides, ThemeFor(item), current);
            }
            else
            {
                LiveControl.ReloadAround(item, slides, ThemeFor(item));
            }
        }
        else if (Live.Item is OverviewItem)
        {
            // A song's title or verses on the hymn board.
            RefreshOverviews();
        }
    }

    /// <summary>
    /// Edits the schedule's own copy of a song. The library keeps its version, unless the user chooses to change it
    /// (or add the song) there too.
    /// </summary>
    /// <param name="draft">Unsaved changes to the song from before a crash, to go on with.</param>
    /// <returns>False when cancelled.</returns>
    private async Task<bool> EditScheduleSongAsync(SongItem item, Song? draft = null)
    {
        var known = await FindInLibraryAsync(item.Song) is not null;
        if (await _dialogs.EditScheduleSongAsync((draft ?? item.Song).Clone(), known) is not { } edit)
        {
            return false;
        }

        var before = item.Song;
        var edited = edit.Song;
        var inLibrary = edit.InLibrary;
        if (inLibrary)
        {
            // Read again: a sync may have changed the library while the editor was open.
            var stored = await FindInLibraryAsync(before);
            if (stored is not null && !IsSameVersion(stored, before) && !IsSameVersion(stored, edited))
            {
                inLibrary = await _dialogs.ConfirmAsync(
                    Loc.T("Change the library"),
                    Loc.F("The song “{0}” in the library is different from the one in this schedule. Replace it with your version?", stored.Title),
                    Loc.T("Replace"),
                    Loc.T("This schedule only"));
            }

            if (inLibrary)
            {
                // The ids in a schedule from another computer mean nothing here: 0 adds the song.
                edited.Id = stored?.Id ?? 0;
                edited.SyncId = stored?.SyncId ?? edited.SyncId;
                await _services.Songs.SaveAsync(edited);
                if (stored is not null)
                {
                    FollowLibraryEdit(stored, edited, except: item);
                }
            }
        }

        if (inLibrary || !IsSameVersion(before, edited))
        {
            var after = edited.Clone();
            Document.Edit(item, () => item.Update(before), () => item.Update(after));
        }

        StatusText = inLibrary ? Loc.F("Saved “{0}”.", edited.Title) : Loc.F("“{0}” is changed in this schedule only.", edited.Title);
        return true;
    }

    /// <summary>The library's version of a schedule's song; null when the library does not have it.</summary>
    private async Task<Song?> FindInLibraryAsync(Song song)
    {
        if (song.SyncId != Guid.Empty && await _services.Songs.GetBySyncIdAsync(song.SyncId) is { } same)
        {
            return same;
        }

        return song.Id > 0 && await _services.Songs.GetAsync(song.Id) is { } stored && stored.IsSameSong(song) ? stored : null;
    }

    private static bool IsSameVersion(Song one, Song other) =>
        one.HasSameContent(other) && string.Equals(one.ThemeName, other.ThemeName, StringComparison.Ordinal);

    /// <summary>Edits a song in the library.</summary>
    private async Task EditSongAsync(Song song)
    {
        var edited = await _dialogs.EditSongAsync(song);
        if (edited is null)
        {
            return;
        }

        var before = edited.Id > 0 ? await _services.Songs.GetAsync(edited.Id) : null;
        await _services.Songs.SaveAsync(edited);
        var keepsOwn = before is not null && FollowLibraryEdit(before, edited);
        StatusText = keepsOwn
            ? Loc.F("Saved “{0}”. The schedule keeps its own version of this song.", edited.Title)
            : Loc.F("Saved “{0}”.", edited.Title);
    }

    /// <summary>
    /// Schedule items with the song as the library had it follow an edit in the library. An item with other words,
    /// changed for this service, keeps them; returns true when there is one.
    /// </summary>
    private bool FollowLibraryEdit(Song before, Song edited, SongItem? except = null)
    {
        var copies = ScheduleItems.OfType<SongItem>().Where(i => !ReferenceEquals(i, except) && i.Song.IsSameSong(before)).ToArray();
        var updated = copies.Where(i => IsSameVersion(i.Song, before)).ToHashSet();
        foreach (var item in updated)
        {
            item.Update(edited.Clone());
        }

        if (SelectedScheduleItem is SongItem selected && updated.Contains(selected))
        {
            RefreshPreview(Preview.SelectedIndex);
        }

        if (Live.Item is SongItem live && updated.Contains(live))
        {
            Live.Load(live, live.BuildSlides(SlideOptions()), ThemeFor(live), Live.SelectedIndex);
        }

        return copies.Any(i => !updated.Contains(i) && !IsSameVersion(i.Song, edited));
    }

    [RelayCommand(CanExecute = nameof(HasSongSelection))]
    private async Task DeleteSelectedSongAsync()
    {
        if (Library.SelectedSong is not { } summary)
        {
            return;
        }

        if (await _dialogs.ConfirmAsync(Loc.T("Delete song"), Loc.F("Delete “{0}” from the library? This cannot be undone.", summary.Title), Loc.T("Delete")))
        {
            await _services.Songs.DeleteAsync(summary.Id);
            StatusText = Loc.F("Deleted “{0}”.", summary.Title);
        }
    }

    [RelayCommand(CanExecute = nameof(HasSongSelection))]
    private async Task PrintSelectedSongAsync()
    {
        if (Library.SelectedSong is { } summary && await _services.Songs.GetAsync(summary.Id) is { } song)
        {
            await PrintSongsAsync([song], song.Title);
        }
    }

    [RelayCommand(CanExecute = nameof(HasScheduleSongs))]
    private Task PrintScheduleSongsAsync() =>
        PrintSongsAsync([.. ScheduleItems.OfType<SongItem>().Select(i => i.Song)], Loc.F("Songs {0}", DateTime.Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)));

    private bool HasScheduleSongs() => ScheduleItems.OfType<SongItem>().Any();

    /// <summary>
    /// Saves song sheets (lyrics, optionally with chords) as a web page and opens it in the browser, which
    /// prints any script well and can save a PDF. Avalonia has no printing API of its own.
    /// </summary>
    private async Task PrintSongsAsync(IReadOnlyList<Song> songs, string name)
    {
        if (await _dialogs.ShowSongSheetOptionsAsync(songs) is not { } options)
        {
            return;
        }

        // Linux only refuses '/', but the sheet may end up on Windows or a USB stick.
        var invalid = Path.GetInvalidFileNameChars().Concat(['<', '>', ':', '"', '/', '\\', '|', '?', '*']).ToHashSet();
        var safeName = new string([.. name.Select(c => invalid.Contains(c) ? '_' : c)]);
        if (await _dialogs.SaveFileAsync(Loc.T("Save song sheet"), safeName + ".html", HtmlFilter) is not { } path)
        {
            return;
        }

        try
        {
            await File.WriteAllTextAsync(path, SongSheetHtml.Render(options.BuildSheets(), name));
            StatusText = Loc.F("Saved {0}.", Path.GetFileName(path));
            await _dialogs.OpenExternallyAsync(path);
        }
        catch (IOException ex)
        {
            await _dialogs.ShowMessageAsync(Loc.T("Could not save the song sheet"), ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            await _dialogs.ShowMessageAsync(Loc.T("Could not save the song sheet"), ex.Message);
        }
    }

    [RelayCommand(CanExecute = nameof(HasPassage))]
    private void AddPassage()
    {
        if (Bible.Passage is { } passage)
        {
            AddItem(passage.Copy());
        }
    }

    [RelayCommand]
    private async Task AddImagesAsync()
    {
        foreach (var file in await _dialogs.OpenFilesAsync(Loc.T("Add images"), ImageFilter))
        {
            AddItem(new ImageItem(file));
        }
    }

    /// <summary>Pictures picked together become one item with a slide per picture.</summary>
    [RelayCommand]
    private async Task AddImageGroupAsync()
    {
        var files = (await _dialogs.OpenFilesAsync(Loc.T("Add an image group"), ImageFilter)).Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (files.Count > 0)
        {
            AddItem(new ImageGroupItem(ImageGroupItem.TitleFor(files), files));
        }
    }

    [RelayCommand]
    private async Task AddVideoAsync()
    {
        foreach (var file in await _dialogs.OpenFilesAsync(Loc.T("Add videos"), VideoFilter))
        {
            AddItem(new VideoItem(file));
        }
    }

    [RelayCommand]
    private async Task AddPresentationAsync()
    {
        foreach (var file in await _dialogs.OpenFilesAsync(Loc.T("Add presentations"), PresentationFilter))
        {
            AddItem(new PresentationItem(file));
        }
    }

    [RelayCommand]
    private async Task AddAudioAsync()
    {
        foreach (var file in await _dialogs.OpenFilesAsync(Loc.T("Add audio"), AudioFilter))
        {
            AddItem(new AudioItem(file));
        }
    }

    [RelayCommand]
    private async Task AddWebAsync()
    {
        if (await _dialogs.EditWebAsync(string.Empty, string.Empty) is { CleanAddress: { } address } added)
        {
            AddItem(new WebItem(added.ResolvedTitle, address));
        }
    }

    [RelayCommand]
    private async Task AddDesignAsync()
    {
        if (await _dialogs.EditDesignAsync(Loc.T("Own slides"), [], ThemeFor(null), 0, false) is { } edited)
        {
            AddItem(new DesignItem(edited.ResolvedTitle, edited.Pages) { AdvanceSeconds = edited.Timing.Seconds, Loop = edited.Timing.Loop });
        }
    }

    [RelayCommand]
    private async Task AddAnnouncementAsync()
    {
        if (await _dialogs.EditAnnouncementAsync(Loc.T("Announcement"), string.Empty) is { } edited)
        {
            AddItem(new TextItem(string.IsNullOrWhiteSpace(edited.Title) ? Loc.T("Announcement") : edited.Title.Trim(), edited.Text)
            {
                BackgroundPath = edited.BackgroundPath,
                BackgroundName = edited.BackgroundName,
                Heading = NullIfBlank(edited.Heading),
                Link = NullIfBlank(edited.Link),
                AdvanceSeconds = edited.Timing.Seconds,
                Loop = edited.Timing.Loop,
            });
        }
    }

    private static string? NullIfBlank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>The slide options of the settings, with this schedule for the order of service overview.</summary>
    private SlideOptions SlideOptions() => _services.Settings.ToSlideOptions() with { ScheduleItems = ScheduleItems };

    /// <summary>Adds the order of service: the titles of the other items, kept up to date.</summary>
    [RelayCommand]
    private void AddOverview() => AddItem(new OverviewItem(Loc.T("Order of service")));

    /// <summary>Adds a hymn board (liedbord): the songs by song book, number and verses, kept up to date.</summary>
    [RelayCommand]
    private void AddHymnBoard() => AddItem(new OverviewItem(Loc.T("Hymn board")) { IsHymnBoard = true });

    [RelayCommand]
    private async Task AddCountdownAsync()
    {
        if (await _dialogs.EditCountdownAsync(Loc.T("Countdown"), new CountdownSpec { Text = Loc.T("The service starts in {time}") }) is { } edited)
        {
            AddItem(new CountdownItem(edited.ResolvedTitle, edited.ToSpec()));
        }
    }

    [RelayCommand]
    private Task ShowNoticesAsync() => _dialogs.ShowNoticesAsync(Notices);

    private void AddItem(ScheduleItem item)
    {
        var index = SelectedScheduleItem is null ? ScheduleItems.Count : ScheduleItems.IndexOf(SelectedScheduleItem) + 1;
        Document.Insert(index, item);
        SelectedScheduleItem = item;
    }

    // ---- Schedule ----

    private bool HasSelection() => SelectedScheduleItem is not null;

    private bool HasSongSelection() => Library.SelectedSong is not null;

    private bool HasPassage() => Bible.Passage is not null;

    private bool HasScheduleItems() => ScheduleItems.Count > 0;

    private bool IsLive() => Live.Item is not null;

    public bool IsScheduleEmpty => ScheduleItems.Count == 0;

    /// <summary>Re-evaluates commands whose availability depends on the schedule contents or order.</summary>
    private void OnScheduleChanged()
    {
        MoveUpCommand.NotifyCanExecuteChanged();
        MoveDownCommand.NotifyCanExecuteChanged();
        SaveScheduleCommand.NotifyCanExecuteChanged();
        SaveScheduleAsCommand.NotifyCanExecuteChanged();
        SaveScheduleToPortalCommand.NotifyCanExecuteChanged();
        PrintScheduleSongsCommand.NotifyCanExecuteChanged();
        SendScheduleToPlanningCenterCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(IsScheduleEmpty));
        RememberLivePlace();
        CheckFiles(ScheduleItems.Where(i => _checked.Add(i)));
        PreparePresentations();

        RefreshOverviews();
    }

    // The order of service and the hymn board follow the schedule: its order, titles and the verses chosen.
    private void RefreshOverviews()
    {
        if (SelectedScheduleItem is OverviewItem)
        {
            RefreshPreview(Preview.SelectedIndex);
        }

        if (Live.Item is OverviewItem overview)
        {
            LiveControl.Reload(overview, overview.BuildSlides(SlideOptions()), ThemeFor(overview), Live.SelectedIndex);
        }
    }

    // Items whose files were checked when they came into the schedule; checked again when they go live.
    private readonly HashSet<ScheduleItem> _checked = [];

    // Items marked because a file was missing; the mark goes when the file is back.
    private readonly HashSet<ScheduleItem> _missingFiles = [];

    /// <summary>Marks items whose pictures, videos or presentations are not there (any more).</summary>
    private void CheckFiles(IEnumerable<ScheduleItem> items) => _ = CheckFilesAsync(items, FileProbe.Wait);

    // Looks for the items' files off the UI thread: a network share that is gone can take half a minute to answer,
    // which must not freeze the screen while going live. What is known within the wait is applied at once (local
    // files always are), the rest when it is known. Without a wait, the task ends when all is applied.
    private Task CheckFilesAsync(IEnumerable<ScheduleItem> items, TimeSpan? wait)
    {
        var work = items.Select(i => (Item: i, Files: i.Files.ToArray())).ToArray();
        if (work.Length == 0)
        {
            return Task.CompletedTask;
        }

        var check = Task.Run(() => work.Select(w => (w.Item, Missing: w.Files.FirstOrDefault(f => !File.Exists(f)))).ToArray());
        if (wait is { } limit && check.Wait(limit))
        {
            ApplyFileCheck(check.Result);
            return Task.CompletedTask;
        }

        return ApplyFileCheckAsync(check);
    }

    private async Task ApplyFileCheckAsync(Task<(ScheduleItem Item, string? Missing)[]> check) => ApplyFileCheck(await check);

    private void ApplyFileCheck(IEnumerable<(ScheduleItem Item, string? Missing)> results)
    {
        foreach (var (item, missing) in results)
        {
            if (missing is not null)
            {
                var message = Loc.F("The file {0} was not found.", MediaName(item, missing));
                if (item.Problem != message)
                {
                    item.Problem = message;
                    _missingFiles.Add(item);
                    ReportProblem($"{item.Title}: {message}", item);
                }
            }
            else if (_missingFiles.Remove(item))
            {
                item.Problem = null;

                // Pictures that could not be loaded while missing are loaded now, on screen too.
                foreach (var file in item.Files)
                {
                    ImageCache.Forget(file);
                }
            }
        }
    }

    /// <summary>Tools > Check before the service: shows what could go wrong, and selects the item the user picks.</summary>
    [RelayCommand]
    private async Task CheckServiceAsync()
    {
        if (await _dialogs.ShowServiceCheckAsync(RunServiceCheckAsync) is { } item && ScheduleItems.Contains(item))
        {
            SelectedScheduleItem = item;
        }
    }

    /// <summary>Tools > Rehearse the service: the whole service on this screen with timing, and a report at the end.</summary>
    [RelayCommand]
    private async Task RehearseAsync()
    {
        var settings = _services.Settings;
        var screens = _projector?.Screens ?? [];
        var projector = Core.Settings.ScreenMatcher.ForProjector(screens, settings, _projector?.MainWindowScreen) is { } index && index < screens.Count ? screens[index] : null;
        var aspect = projector is { Width: > 0, Height: > 0 } ? projector.Width / (double)projector.Height : 16.0 / 9;
        var measure = new Controls.SlideView { MinFontSize = settings.MinFontSize, MaxFontSize = settings.MaxFontSize };
        var options = SlideOptions();
        var rehearsal = new RehearsalViewModel(new RehearsalSetup
        {
            Items = [.. ScheduleItems],
            SlidesOf = item =>
            {
                try
                {
                    return item.BuildSlides(options);
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException or FormatException)
                {
                    return [];
                }
            },
            ThemeOf = ThemeFor,
            ServiceCheck = RunServiceCheckAsync,
            Overflows = (slide, theme) => measure.Overflows(slide, theme, new Avalonia.Size(1080 * aspect, 1080)),
            Title = Document.Title,
            AspectRatio = aspect,
            MinFontSize = settings.MinFontSize,
            MaxFontSize = settings.MaxFontSize,
        });
        if (await _dialogs.ShowRehearsalAsync(rehearsal) is { } item && ScheduleItems.Contains(item))
        {
            SelectedScheduleItem = item;
        }
    }

    /// <summary>
    /// Runs the pre-service check now: files are looked at again and presentations still being prepared are
    /// waited for, so a failed presentation is found. Items with an error get a warning badge.
    /// </summary>
    public async Task<IReadOnlyList<CheckFinding>> RunServiceCheckAsync()
    {
        await CheckFilesAsync(ScheduleItems, wait: null);
        PreparePresentations();
        await Task.WhenAll(ScheduleItems.Select(i => _prepareTasks.TryGetValue(i, out var task) ? task : Task.CompletedTask));
        var findings = ServiceCheck.Run(new ServiceCheckInput
        {
            Items = [.. ScheduleItems],
            Settings = _services.Settings,
            Screens = _projector?.Screens ?? [],
            MainWindowScreen = _projector?.MainWindowScreen,
            NdiProblem = _projector?.NdiProblem,
            MediaUnavailable = ScheduleItems.Any(i => i is VideoItem or AudioItem or WebItem { IsStreamed: true }) ? LiveControl.Playback.Availability() : null,
            IsModified = Document.IsModified,
            ThemeOf = ThemeFor,
        });

        foreach (var finding in findings.Where(f => f.Level == CheckLevel.Error))
        {
            finding.Item?.Problem ??= finding.Message;
        }

        StatusText = ServiceCheckViewModel.Describe(findings);
        return findings;
    }

    // A schedule file stores media under made-up names: show the name it had when it was added.
    private static string MediaName(ScheduleItem item, string path) => item switch
    {
        ImageGroupItem => Path.GetFileName(path),
        TextItem { BackgroundName: { Length: > 0 } name } => name,
        TextItem => Path.GetFileName(path),
        DesignItem design => design.NameOf(path) ?? Path.GetFileName(path),
        _ => item.Files.Count == 1 && item.Title.Length > 0 ? item.Title : Path.GetFileName(path),
    };

    private readonly HashSet<ScheduleItem> _preparing = [];

    // The preparation of each presentation, so the pre-service check can wait for the ones still running.
    private readonly Dictionary<ScheduleItem, Task> _prepareTasks = [];

    /// <summary>Renders the pages of presentations that were added or opened, in the background.</summary>
    private void PreparePresentations()
    {
        RefreshOnlinePassages();
        foreach (var item in ScheduleItems.OfType<PresentationItem>())
        {
            if (item.Pages.Count == 0 && item.Problem is null && _preparing.Add(item))
            {
                _prepareTasks[item] = PreparePagesAsync(item, async () =>
                {
                    var pages = await _services.Presentations.PrepareAsync(item.Path);
                    item.Notes = await _services.Presentations.NotesAsync(item.Path);
                    item.Pages = pages;
                });
            }
        }

        foreach (var song in ScheduleItems.OfType<SongItem>())
        {
            if (song is { ShowSheetMusic: true, SheetPages.Count: 0, Problem: null, SheetMusic: { } sheet } && _preparing.Add(song))
            {
                _prepareTasks[song] = PreparePagesAsync(song, async () => song.SheetPages = await _services.Presentations.PrepareSheetAsync(sheet));
            }
        }
    }

    private async Task PreparePagesAsync(ScheduleItem item, Func<Task> prepare)
    {
        try
        {
            await prepare();
        }
        catch (PresentationException ex)
        {
            item.Problem = ex.Message;
        }
        catch (Exception ex)
        {
            // Runs unobserved in the background: any failure must end in a message, never in "Preparing" forever.
            item.Problem = Loc.F("The presentation could not be opened ({0}).", $"{ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            _preparing.Remove(item);
        }

        if (item.Problem is { } problem)
        {
            ReportProblem($"{item.Title}: {problem}", item);
        }

        // Show the pages wherever the item is already on screen.
        if (ReferenceEquals(SelectedScheduleItem, item))
        {
            RefreshPreview(0);
        }

        if (ReferenceEquals(Live.Item, item))
        {
            LiveControl.Reload(item, item.BuildSlides(SlideOptions()), ThemeFor(item), 0);
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void RemoveFromSchedule()
    {
        if (SelectedScheduleItem is not { } item)
        {
            return;
        }

        var index = ScheduleItems.IndexOf(item);
        Document.Remove(item);
        if (ReferenceEquals(Live.Item, item) && _services.Settings.ClearLiveOnRemove)
        {
            LiveControl.Clear(remember: false);
        }

        SelectedScheduleItem = ScheduleItems.Count == 0 ? null : ScheduleItems[Math.Min(index, ScheduleItems.Count - 1)];
    }

    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    private void MoveUp() => Move(-1);

    [RelayCommand(CanExecute = nameof(CanMoveDown))]
    private void MoveDown() => Move(1);

    private bool CanMoveUp() => SelectedScheduleItem is { } item && ScheduleItems.IndexOf(item) > 0;

    private bool CanMoveDown() => SelectedScheduleItem is { } item && ScheduleItems.IndexOf(item) is var i && i >= 0 && i < ScheduleItems.Count - 1;

    private void Move(int delta)
    {
        if (SelectedScheduleItem is not { } item)
        {
            return;
        }

        if (Document.Move(item, ScheduleItems.IndexOf(item) + delta))
        {
            SelectedScheduleItem = item;
        }
    }

    public void MoveItem(ScheduleItem item, int newIndex)
    {
        if (Document.Move(item, newIndex))
        {
            SelectedScheduleItem = item;
        }
    }

    [RelayCommand]
    private async Task NewScheduleAsync()
    {
        if (!await ConfirmDiscardAsync())
        {
            return;
        }

        Document.Replace(new Schedule());
    }

    /// <summary>
    /// Starts a schedule from the standard liturgy or a saved template; the same window saves the schedule on screen
    /// as a template.
    /// </summary>
    [RelayCommand]
    private async Task NewScheduleFromTemplateAsync()
    {
        var templates = new TemplatesViewModel(_services.Paths.TemplatesDirectory, _services.Paths.EmbeddedMediaDirectory, Document.Schedule);
        if (!await _dialogs.ShowTemplatesAsync(templates) || !await ConfirmDiscardAsync())
        {
            return;
        }

        try
        {
            if (await templates.OpenSelectedAsync() is { } schedule)
            {
                Document.Replace(schedule);
                StatusText = Loc.F("Made a schedule from “{0}”. Add the songs and readings, then save it.", templates.SelectedTemplate!.ToString());
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            await _dialogs.ShowMessageAsync(Loc.T("Could not open schedule"), Loc.F("{0} could not be opened.", templates.SelectedTemplate!.ToString()) + " " + ex.Message);
        }
    }

    [RelayCommand]
    private async Task OpenScheduleAsync()
    {
        if (!await ConfirmDiscardAsync())
        {
            return;
        }

        var path = await _dialogs.OpenFileAsync(Loc.T("Open schedule"), ScheduleFilter, QueleaScheduleFilter);
        if (path is not null)
        {
            await OpenScheduleFileAsync(path);
        }
    }

    public async Task OpenScheduleFileAsync(string path)
    {
        try
        {
            StatusText = await Document.OpenAsync(path);
        }
        catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException or System.Xml.XmlException)
        {
            // The parser's own words ("Central Directory corrupt") mean nothing to a user.
            await _dialogs.ShowMessageAsync(Loc.T("Could not open schedule"),
                Loc.F("{0} is not a Cantibeam or Quelea schedule, or it is damaged.", Path.GetFileName(path)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await _dialogs.ShowMessageAsync(Loc.T("Could not open schedule"), Loc.F("{0} could not be opened.", Path.GetFileName(path)) + " " + ex.Message);
        }
    }

    [RelayCommand(CanExecute = nameof(HasScheduleItems))]
    private async Task SaveScheduleAsync()
    {
        if (Document.SavePath is { } path)
        {
            await SaveToAsync(path);
        }
        else
        {
            await SaveScheduleAsAsync();
        }
    }

    [RelayCommand(CanExecute = nameof(HasScheduleItems))]
    private async Task SaveScheduleAsAsync()
    {
        var path = await _dialogs.SaveFileAsync(Loc.T("Save schedule"), Loc.F("Service {0}", DateTime.Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)) + ScheduleFile.Extension, ScheduleFilter);
        if (path is not null)
        {
            await SaveToAsync(path);
        }
    }

    private async Task SaveToAsync(string path)
    {
        try
        {
            await Document.SaveAsync(path);
            StatusText = Loc.F("Saved {0}.", Path.GetFileName(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await _dialogs.ShowMessageAsync(Loc.T("Could not save schedule"), ex.Message);
        }
    }

    /// <summary>How the sync with the portal stands, for the status bar.</summary>
    [ObservableProperty]
    public partial string PortalStatus { get; private set; }

    /// <summary>
    /// When switched on in the options, asks GitHub for a newer release and offers to open its download page.
    /// Called once the start is over, so a slow network holds nothing up; No simply carries on.
    /// </summary>
    public async Task OfferUpdateAsync()
    {
        if (!_services.Settings.CheckForUpdates || await _updates.FindAsync() is not { } update)
        {
            return;
        }

        var question = Loc.F("Cantibeam {0} is available; you have {1}.", Core.Updates.UpdateCheck.Display(update.Version), Core.Updates.UpdateCheck.Display(UpdateChecker.CurrentVersion))
            + "\n\n" + Loc.T("Download the update now?");
        if (!await _dialogs.ConfirmAsync(Loc.T("Update available"), question, Loc.T("Yes"), Loc.T("No")))
        {
            return;
        }

        try
        {
            await _dialogs.OpenWebPageAsync(update.ReleasePage);
        }
        catch (InvalidOperationException ex)
        {
            await _dialogs.ShowMessageAsync(Loc.T("Update available"), ex.Message);
        }
    }

    /// <summary>
    /// When linked: starts the sync (now and every ten minutes), and offers to open today's final schedule from the
    /// portal. Drafts are never opened by themselves.
    /// </summary>
    private async Task StartPortalAsync()
    {
        if (!_portal.IsLinked)
        {
            return;
        }

        _portal.Start();
        if (await PortalSync.TodaysScheduleAsync(_portal.Client, DateOnly.FromDateTime(DateTime.Today)) is not { } today)
        {
            return;
        }

        if (!await _dialogs.ConfirmAsync(Loc.T("Today's schedule"), Loc.F("The portal has a schedule for today: “{0}”. Open it?", today.Title), Loc.T("Open")))
        {
            return;
        }

        if (!await ConfirmDiscardAsync())
        {
            return;
        }

        try
        {
            if (await PortalViewModel.DownloadWithProgressAsync(_dialogs, _portal, today) is { } path)
            {
                await OpenScheduleFileAsync(path);
            }
        }
        catch (Exception ex) when (ex is PortalClientException or IOException or UnauthorizedAccessException)
        {
            await _dialogs.ShowMessageAsync(Loc.T("Could not open schedule"), ex is PortalClientException portalError ? PortalViewModel.Describe(portalError) : ex.Message);
        }
    }

    /// <summary>Tools > Portal: the link with the portal, its schedules, and sending the open schedule.</summary>
    [RelayCommand]
    private async Task ShowPortalAsync()
    {
        Func<string, Task<bool>>? save = ScheduleItems.Count == 0 ? null : async path =>
        {
            await SaveCopyAsync(path);
            return true;
        };
        var vm = new PortalViewModel(_portal, _services, _dialogs, async path =>
        {
            if (await ConfirmDiscardAsync())
            {
                await OpenScheduleFileAsync(path);
            }
        }, save, Document.FilePath is { } file ? Path.GetFileNameWithoutExtension(file) : null, Document.SavePath);
        await _dialogs.ShowPortalAsync(vm);
        PortalStatus = PortalViewModel.SyncLine(_portal.Sync);
    }

    // A copy of the open schedule with its media inside, for the portal: the open schedule keeps its own file and unsaved state.
    private async Task SaveCopyAsync(string path)
    {
        var schedule = Document.Schedule;
        var (file, modified) = (schedule.FilePath, schedule.IsModified);
        try
        {
            await ScheduleFile.SaveAsync(schedule, path, embedMedia: true);
        }
        finally
        {
            (schedule.FilePath, schedule.IsModified) = (file, modified);
        }
    }

    /// <summary>
    /// File > Save schedule to the portal: saves the open schedule here and puts its items over the schedule on the
    /// portal it came from. A schedule that did not come from the portal opens Tools > Portal, to send it as a new
    /// draft. When someone changed it on the portal in the meantime, nothing is overwritten: it can go as a new draft.
    /// </summary>
    [RelayCommand(CanExecute = nameof(HasScheduleItems))]
    private async Task SaveScheduleToPortalAsync()
    {
        var link = _portal.ScheduleFor(Document.SavePath);
        if (!_portal.IsLinked || link is null)
        {
            await ShowPortalAsync();
            return;
        }

        var path = Document.SavePath!;
        if (Document.IsModified)
        {
            await SaveToAsync(path);
            if (Document.IsModified)
            {
                return;
            }
        }

        var temp = Path.Combine(Path.GetTempPath(), "cantibeam-send-" + Guid.NewGuid().ToString("N") + ScheduleFile.Extension);
        try
        {
            await SaveCopyAsync(temp);
            try
            {
                Cantibeam.Sync.Contracts.ScheduleSummaryDto saved;
                try
                {
                    saved = await _portal.SaveScheduleAsync(path, temp);
                }
                catch (PortalClientException ex) when (ex.Status == PortalClient.ReadyStatus)
                {
                    // Ready is what the church computers pick up: it changes only after a step back its user agrees to.
                    if (!await _dialogs.ConfirmAsync(Loc.T("Save schedule to the portal"),
                            Loc.F("“{0}” is ready on the portal. To save your changes it goes back to draft there: the Cantibeam computers no longer pick it up until someone marks it as ready again on the portal. Save your changes?", link.Title),
                            Loc.T("Back to draft and save")))
                    {
                        return;
                    }

                    saved = await _portal.SaveScheduleAsync(path, temp, reopen: true);
                }

                StatusText = Loc.F("Saved “{0}” on the portal.", saved.Title);
            }
            catch (PortalClientException ex) when (ex.Failure == PortalFailure.Changed)
            {
                if (!await _dialogs.ConfirmAsync(Loc.T("Save schedule to the portal"),
                        Loc.F("“{0}” was changed on the portal after you opened it, or someone is editing it there now ({1}). Your changes are not saved over theirs. Send your version as a new draft instead?", link.Title, ex.Message),
                        Loc.T("Send as draft")))
                {
                    return;
                }

                var sent = await _portal.SendScheduleAsync(path, temp, link.Date, link.Title);
                StatusText = Loc.F("“{0}” is on the portal as a draft for {1}.", sent.Title, sent.Date.ToString("d", System.Globalization.CultureInfo.CurrentCulture));
            }
        }
        catch (PortalClientException ex)
        {
            await _dialogs.ShowMessageAsync(Loc.T("Could not save schedule"), PortalViewModel.Describe(ex));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await _dialogs.ShowMessageAsync(Loc.T("Could not save schedule"), ex.Message);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>Syncs with the portal now, from the status bar.</summary>
    [RelayCommand]
    private async Task SyncPortalAsync()
    {
        if (!_portal.IsLinked)
        {
            await ShowPortalAsync();
            return;
        }

        await _portal.Sync.SyncNowAsync();
        if (_portal.Sync.LastError is { } error)
        {
            StatusText = Loc.F("The sync with the portal failed: {0}", error);
        }
    }

    private void OnPortalStatusChanged(object? sender, EventArgs e) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() => PortalStatus = PortalViewModel.SyncLine(_portal.Sync));

    // Songs, Bibles or media came from the portal: show them.
    private void OnPortalLibraryChanged(object? sender, SyncReport report) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
        {
            await Library.RefreshAsync();
            if (report.FilesDownloaded > 0 || report.FilesDeleted > 0)
            {
                await _services.LoadBiblesAsync();
            }
        });

    /// <summary>
    /// Asks to save the open schedule before it goes away: at closing, and before another schedule takes its place.
    /// Returns false when that must not happen: the user cancelled, also in the window for the file name, or it could not be saved.
    /// </summary>
    public async Task<bool> ConfirmDiscardAsync()
    {
        if (!Document.IsModified || ScheduleItems.Count == 0)
        {
            return true;
        }

        switch (await _dialogs.AskToSaveAsync(Loc.T("Unsaved schedule"), Loc.T("The current schedule has unsaved changes. Do you want to save them?")))
        {
            case UnsavedChoice.Save:
                await SaveScheduleAsync();
                return !Document.IsModified;
            case UnsavedChoice.Discard:
                return true;
            default:
                return false;
        }
    }

    /// <summary>Another schedule was opened: the live item went with the old one, so treat it like a removed item.</summary>
    private void OnScheduleReplaced()
    {
        ScheduleReport = null; // About the schedule that was there; a new one gets its report after this.
        _livePlace = -1; // A place in the old schedule means nothing in the new one.
        if (Live.Item is { } live && !ScheduleItems.Contains(live) && _services.Settings.ClearLiveOnRemove)
        {
            LiveControl.Clear(remember: false);
        }

        OnPropertyChanged(nameof(ScheduleItems));
        SelectedScheduleItem = ScheduleItems.FirstOrDefault();
    }


    /// <summary>After a crash: offers the schedule and the song that were being worked on.</summary>
    private async Task OfferRecoveryAsync()
    {
        var leftovers = _services.Recovery.FindLeftovers();
        if (leftovers.Count == 0)
        {
            return;
        }

        // Newest first. Every session is offered: one schedule can be restored (an older one waits for the next
        // start rather than replace it), and every song draft. What was offered is not offered again.
        var scheduleRestored = false;
        foreach (var session in leftovers)
        {
            if (session.HasSchedule && scheduleRestored)
            {
                continue;
            }

            try
            {
                if (session.HasSchedule)
                {
                    scheduleRestored = await OfferRecoveredScheduleAsync(session);
                }

                if (session.HasSongDraft)
                {
                    await OfferRecoveredSongAsync(session);
                }
            }
            finally
            {
                _services.Recovery.Discard(session.Id);
            }
        }
    }

    private async Task<bool> OfferRecoveredScheduleAsync(Core.Recovery.RecoveredSession session)
    {
        try
        {
            var name = session.ScheduleName ?? Loc.T("Untitled schedule");
            var message = Loc.F("Cantibeam did not close properly. The schedule “{0}” had changes that were not saved (last change {1:t} on {1:d}, items: {2}). Restore it?", name, session.SavedAt.LocalDateTime, session.ItemCount);
            if (await _dialogs.ConfirmAsync(Loc.T("Restore unsaved work"), message, Loc.T("Restore"))
                && await Document.RestoreAsync(session))
            {
                StatusText = Loc.T("The unsaved schedule was restored. Save it to keep it.");
                return true;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            await _dialogs.ShowMessageAsync(Loc.T("Restore unsaved work"), Loc.F("The unsaved work could not be restored: {0}", ex.Message));
        }

        return false;
    }

    /// <summary>Goes on editing a schedule's song; when the schedule was not restored, the song is added to this one.</summary>
    private async Task EditRecoveredScheduleSongAsync(Song draft)
    {
        // The title may be what was being changed, so the ids come first.
        var songs = ScheduleItems.OfType<SongItem>().ToArray();
        var item = songs.FirstOrDefault(i => i.Song.SyncId != Guid.Empty && i.Song.SyncId == draft.SyncId)
                   ?? songs.FirstOrDefault(i => i.Song.SyncId == draft.SyncId && i.Song.Id > 0 && i.Song.Id == draft.Id)
                   ?? songs.FirstOrDefault(i => i.Song.IsSameSong(draft) || (i.Song.Id == 0 && draft.Id == 0 && i.Song.Title == draft.Title));
        if (item is not null)
        {
            SelectedScheduleItem = item;
            await EditScheduleSongAsync(item, draft);
            return;
        }

        item = new SongItem(draft);
        AddItem(item);
        if (!await EditScheduleSongAsync(item))
        {
            Document.Undo();
        }
    }

    private async Task OfferRecoveredSongAsync(Core.Recovery.RecoveredSession session)
    {
        try
        {
            if (_services.Recovery.LoadSongDraft(session) is { } draft)
            {
                var title = draft.Title.Length > 0 ? draft.Title : Loc.T("Untitled");
                if (await _dialogs.ConfirmAsync(Loc.T("Restore unsaved work"), Loc.F("The song “{0}” was being edited when Cantibeam stopped. Open it in the song editor with those changes?", title), Loc.T("Restore")))
                {
                    if (session.SongIsForSchedule)
                    {
                        await EditRecoveredScheduleSongAsync(draft);
                    }
                    else
                    {
                        await EditSongAsync(draft);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            await _dialogs.ShowMessageAsync(Loc.T("Restore unsaved work"), Loc.F("The unsaved work could not be restored: {0}", ex.Message));
        }
    }

    // ---- Live ----

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void GoLive() => GoLive(keepScreen: false);

    /// <summary>Puts the selected item live; with <paramref name="keepScreen"/> a black screen or the logo stays.</summary>
    private void GoLive(bool keepScreen)
    {
        if (SelectedScheduleItem is not { } item)
        {
            return;
        }

        CheckFiles([item]);
        LiveControl.Show(item, Preview.Slides, Preview.Theme, Math.Max(0, Preview.SelectedIndex), keepScreen);
        RunItemActions(item);
        if (item is SongItem song && _services.Settings.LogSongUsage)
        {
            _songUse = RecordSongUseAsync(song.Song);
        }

        if (IsProjectorOff)
        {
            StatusText = Loc.T("The projector is off. Turn it on with the projector button to show what is live.");
        }
        else if (!IsProjectorOpen)
        {
            _projector?.ShowProjector();
            IsProjectorOpen = _projector?.IsProjectorOpen ?? false;
        }
    }

    private Task _songUse = Task.CompletedTask;

    /// <summary>The last noting of a song in the usage log (tests wait for it).</summary>
    public Task SongUseRecorded => _songUse;

    private async Task RecordSongUseAsync(Core.Songs.Song song)
    {
        try
        {
            await _services.Songs.RecordUseAsync(song, DateTimeOffset.Now);
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or InvalidOperationException)
        {
            // The service goes on; only the log misses this song.
            ReportProblem(Loc.F("The song usage log could not be written: {0}", ex.Message));
        }
    }

    /// <summary>How long after a section letter a digit still belongs to it (Shift+V, then 2 for V2).</summary>
    public static readonly TimeSpan SectionKeyPause = TimeSpan.FromSeconds(1.5);

    private string _sectionKeys = string.Empty;
    private DateTimeOffset _sectionKeyTime;

    /// <summary>Puts the live song at the section <paramref name="key"/> (V1, C, B...); pressing a letter again goes to its next numbered section.</summary>
    [RelayCommand]
    private void JumpToSection(string? key)
    {
        if (!string.IsNullOrWhiteSpace(key) && !Live.JumpTo(key))
        {
            StatusText = Loc.F("This song has no section {0}.", key.Trim().ToUpperInvariant());
        }
    }

    /// <summary>
    /// A key typed to jump to a section: a letter starts a key and jumps at once (C goes to the chorus, V to the next
    /// verse); a digit typed soon after adds to it (V then 2 goes to V2). Returns whether the key was used.
    /// </summary>
    public bool TypeSectionKey(char typed, DateTimeOffset now)
    {
        if (Live.Item is not SongItem)
        {
            return false;
        }

        if (char.IsLetter(typed))
        {
            _sectionKeys = char.ToUpperInvariant(typed).ToString();
        }
        else if (char.IsDigit(typed) && _sectionKeys.Length > 0 && now - _sectionKeyTime <= SectionKeyPause)
        {
            _sectionKeys += typed;
        }
        else
        {
            return false;
        }

        _sectionKeyTime = now;
        JumpToSection(_sectionKeys);
        return true;
    }

    private LibraryExport LibraryFiles => new(_services, _dialogs);

    /// <summary>The backup made at startup (tests wait for it).</summary>
    public Task StartupBackup { get; private set; } = Task.CompletedTask;

    /// <summary>Where automatic backups are kept.</summary>
    private string BackupFolder => Core.Storage.AutomaticBackup.FolderFor(_services.Paths, _services.Settings);

    /// <summary>How long after the start the automatic backup waits, so the program is quick to use first.</summary>
    public TimeSpan StartupBackupDelay { get; set; } = TimeSpan.FromSeconds(5);

    private async Task MakeStartupBackupAsync(int songCount)
    {
        var settings = _services.Settings;
        if (!settings.AutoBackup || (songCount == 0 && !Core.Storage.AutomaticBackup.HasFiles(_services.Paths)))
        {
            return;
        }

        try
        {
            await Task.Delay(StartupBackupDelay);
            var paths = _services.Paths;
            var folder = BackupFolder;
            await Task.Run(() => Core.Storage.AutomaticBackup.RunAsync(paths, folder, settings.AutoBackupKeep, DateTime.Now));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException or ArgumentException or NotSupportedException)
        {
            ReportProblem(Loc.F("The automatic backup could not be made: {0}", ex.Message));
        }
    }

    [RelayCommand]
    private async Task RestoreBackupAsync()
    {
        var paths = _services.Paths;
        var folder = BackupFolder;
        var backups = await Task.Run(() => Core.Storage.AutomaticBackup.List(folder, paths.BackupsDirectory));
        if (await _dialogs.ShowRestoreBackupAsync(backups, folder) is not { } file)
        {
            return;
        }

        if (!await _dialogs.ConfirmAsync(Loc.T("Restore backup"),
                Loc.F("Restore {0}? Songs, settings, Bibles, media and schedules are replaced by those in the backup. What is there now is saved as a backup first. Cantibeam closes and starts again to do this.", Path.GetFileName(file)),
                Loc.T("Restore and start again")))
        {
            return;
        }

        try
        {
            Core.Storage.LibraryRestore.Plan(paths, file);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            await _dialogs.ShowMessageAsync(Loc.T("Restore backup"), ex.Message);
            return;
        }

        if (!await _dialogs.RestartAsync())
        {
            Core.Storage.LibraryRestore.Cancel(paths);
        }
    }

    [RelayCommand]
    private async Task BackUpLibraryAsync()
    {
        if (await LibraryFiles.BackUpAsync() is { } status)
        {
            StatusText = status;
        }
    }

    [RelayCommand]
    private async Task ExportSongsAsync(Core.Songs.SongExportFormat format)
    {
        if (await LibraryFiles.ExportSongsAsync(format) is { } status)
        {
            StatusText = status;
        }
    }

    [RelayCommand]
    private Task ShowDuplicatesAsync() => _dialogs.ShowDuplicatesAsync();

    [RelayCommand]
    private Task ShowSongDetailsAsync() => _dialogs.ShowSongDetailsAsync();

    /// <summary>Library > Suggest songs for a theme: the AI service chooses from the library; a chosen song goes to the end of the schedule.</summary>
    [RelayCommand]
    private async Task SuggestSongsAsync()
    {
        if (await _ai.RequireAsync() is { } ai)
        {
            await _dialogs.ShowSongSuggestionsAsync(ai, song => AddItem(new SongItem(song)));
        }
    }

    [RelayCommand]
    private Task ShowSongUsageAsync() => _dialogs.ShowSongUsageAsync();

    [RelayCommand]
    private Task ShowReportAsync(Core.Reports.ReportKind kind) => _dialogs.ShowReportsAsync(kind);

    /// <summary>Deletes song uses older than the years the log is kept (Options > General > Reports).</summary>
    public async Task ApplyUsageRetentionAsync()
    {
        var years = Math.Clamp(_services.Settings.SongUsageKeepYears, 1, 100);
        try
        {
            await _services.Songs.DeleteUsesBeforeAsync(DateTimeOffset.Now.AddYears(-years));
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or InvalidOperationException)
        {
            ReportProblem(Loc.F("Old song usage could not be removed: {0}", ex.Message));
        }
    }

    [RelayCommand(CanExecute = nameof(IsLive))]
    private void NextSlide()
    {
        if (Live.MoveNext())
        {
            return;
        }

        // At the end of an item, optionally continue with the next schedule item.
        if (_services.Settings.AdvanceToNextItem && Live.Item is { } item)
        {
            var index = ScheduleItems.IndexOf(item);
            if (index >= 0 && index + 1 < ScheduleItems.Count)
            {
                // Stepping on keeps black or the logo, as stepping back and stepping within an item do.
                SelectedScheduleItem = ScheduleItems[index + 1];
                GoLive(keepScreen: true);
            }
        }
    }

    [RelayCommand(CanExecute = nameof(IsLive))]
    private void PreviousSlide()
    {
        if (Live.MovePrevious())
        {
            return;
        }

        if (_services.Settings.AdvanceToNextItem && Live.Item is { } item)
        {
            var index = ScheduleItems.IndexOf(item);
            if (index > 0)
            {
                SelectedScheduleItem = ScheduleItems[index - 1];
                LiveControl.Reload(SelectedScheduleItem, Preview.Slides, Preview.Theme, Preview.Slides.Count - 1);
            }
        }
    }

    [RelayCommand]
    private void ToggleBlack() => LiveControl.IsBlack = !LiveControl.IsBlack;

    [RelayCommand]
    private void ToggleHideText() => LiveControl.IsTextHidden = !LiveControl.IsTextHidden;

    /// <summary>Takes the theme's background off the projector, or puts it back; the text stays.</summary>
    [RelayCommand]
    private void ToggleHideBackground() => LiveControl.IsBackgroundHidden = !LiveControl.IsBackgroundHidden;

    /// <summary>Takes the scrolling notices off the projector, or puts them back; they stay in the list.</summary>
    [RelayCommand]
    private void ToggleHideNotices() => LiveControl.AreNoticesHidden = !LiveControl.AreNoticesHidden;

    private readonly SharedMicrophone _speech;

    /// <summary>Live captions of what the microphone hears, at the bottom of the projector.</summary>
    public LiveCaptions Captions { get; set; }

    /// <summary>Turns live captions on or off; says what is missing when the AI service cannot make them.</summary>
    [RelayCommand]
    private void ToggleCaptions()
    {
        if (Captions.IsOn)
        {
            Captions.Stop();
            return;
        }

        if (_services.Settings.ToAiConfig() is not { } config || !Ai.AiClient.CanTranscribe(config.Provider))
        {
            StatusText = Loc.T("Live captions need OpenAI, Mistral or an OpenAI-compatible server with speech recognition. Choose one in Options, AI.");
            OnPropertyChanged(nameof(Captions));
            return;
        }

        Captions.Start(null);
    }

    /// <summary>Follows the singing and shows the next slide of a song; optional, with the Vosk recogniser on this computer.</summary>
    public SongFollower Singing
    {
        get => _singing!;
        set
        {
            if (_singing is { } before)
            {
                before.Advance -= OnSingingAdvance;
            }

            _singing = value;
            value.Advance += OnSingingAdvance;
        }
    }

    private SongFollower? _singing;

    /// <summary>Starts or stops following the singing; says what is missing when Vosk is not set up.</summary>
    [RelayCommand]
    private void ToggleSinging()
    {
        if (Singing.IsOn)
        {
            Singing.Stop();
            return;
        }

        if (string.IsNullOrWhiteSpace(_services.Settings.VoskLibraryFolder) || string.IsNullOrWhiteSpace(_services.Settings.VoskModelFolder))
        {
            StatusText = Loc.T("Following the singing needs the Vosk library and a speech model. Choose their folders in Options, AI.");
            OnPropertyChanged(nameof(Singing));
            return;
        }

        Singing.Start(_services.Settings.VoskLibraryFolder, _services.Settings.VoskModelFolder);
        FollowLiveSlide();
    }

    // Only a song is followed, and never past its last slide: what comes after a song is for the operator.
    private void FollowLiveSlide()
    {
        var song = Live.Item is SongItem;
        Singing.Follow(song ? Live.CurrentSlide : null, song ? Live.NextSlide : null);
    }

    private void OnSingingAdvance()
    {
        if (Live.Item is SongItem && !LiveControl.IsBlack && !LiveControl.IsLogoShown)
        {
            Live.MoveNext();
        }
    }

    /// <summary>Lists the Bible passages named in the sermon, to put one on the screen with a click.</summary>
    public ScriptureListener Scripture { get; set; }

    /// <summary>Starts or stops listening for Bible references; says what is missing when the AI service cannot.</summary>
    [RelayCommand]
    private void ToggleScripture()
    {
        if (Scripture.IsOn)
        {
            Scripture.Stop();
            return;
        }

        if (_services.Settings.ToAiConfig() is not { } config || !Ai.AiClient.CanTranscribe(config.Provider))
        {
            StatusText = Loc.T("Listening for Bible references needs OpenAI, Mistral or an OpenAI-compatible server with speech recognition. Choose one in Options, AI.");
            OnPropertyChanged(nameof(Scripture));
            return;
        }

        Scripture.Start();
    }

    /// <summary>Puts a heard reference in the Bible panel, so its passage shows and can be added or shown live.</summary>
    [RelayCommand]
    private void UseHeardReference(string? reference)
    {
        if (!string.IsNullOrWhiteSpace(reference))
        {
            Bible.ReferenceText = reference;
        }
    }

    private Task<IReadOnlyList<string>> DetectScriptureAsync(string transcript, CancellationToken cancellationToken) =>
        _services.Settings.ToAiConfig() is { } config
            ? Ai.ScriptureDetector.DetectAsync(config, transcript, cancellationToken)
            : Task.FromResult<IReadOnlyList<string>>([]);

    // Sends a piece of speech to the AI service chosen in the options, in the language of the interface.
    private Task<string> TranscribeAsync(byte[] wav, CancellationToken cancellationToken)
    {
        if (_services.Settings.ToAiConfig() is not { } config)
        {
            throw new Ai.AiException(Loc.T("Live captions need OpenAI, Mistral or an OpenAI-compatible server with speech recognition. Choose one in Options, AI."));
        }

        var language = string.IsNullOrWhiteSpace(_services.Settings.Language)
            ? System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName
            : _services.Settings.Language[..Math.Min(2, _services.Settings.Language.Length)];
        return Ai.AiClient.TranscribeAsync(config, wav, language, _services.Settings.CaptionModel, cancellationToken);
    }

    private bool HasLogo() => !string.IsNullOrEmpty(LogoPath) && FileProbe.Exists(LogoPath) != false;

    /// <summary>Whether a logo picture is chosen, so the logo can be shown from a remote or a Stream Deck.</summary>
    public bool CanShowLogo => HasLogo();

    /// <summary>Shows or hides the logo; the first time, asks for the picture.</summary>
    [RelayCommand]
    private async Task ToggleLogoAsync()
    {
        if (!LiveControl.IsLogoShown && !HasLogo())
        {
            if (await _dialogs.OpenFileAsync(Loc.T("Choose the logo"), ImageFilter) is not { } path)
            {
                // The toggle button flipped itself when pressed: tell it the logo is still off.
                LiveControl.RefreshLogo();
                return;
            }

            _services.Settings.LogoPath = path;
            await _services.SaveSettingsAsync();
            OnPropertyChanged(nameof(LogoPath));
        }

        if (!LiveControl.IsLogoShown && LogoPath is { } logo)
        {
            // Load the picture before showing it: otherwise the first time shows black until a repaint.
            await ImageCache.GetAsync(logo);
        }

        LiveControl.IsLogoShown = !LiveControl.IsLogoShown;
    }

    [RelayCommand(CanExecute = nameof(IsLive))]
    private void ClearLive()
    {
        var remembered = Live.Item is not null;
        LiveControl.Clear(remember: true);
        _clearIsLatest = remembered;
        _clearedWhileOff = remembered && IsProjectorOff;
        UndoClearLiveCommand.NotifyCanExecuteChanged();
        NotifyUndo();
        if (remembered)
        {
            StatusText = Loc.T("Live cleared. Press Ctrl+Z to put it back.");
        }
    }

    private bool CanUndoClearLive() => LiveControl.CanUndoClear(ScheduleItems);

    /// <summary>Puts back what Clear live took off, at the same slide, unless something else went live since.</summary>
    [RelayCommand(CanExecute = nameof(CanUndoClearLive))]
    private void UndoClearLive()
    {
        LiveControl.UndoClear(ScheduleItems);
        _clearIsLatest = false;
        UndoClearLiveCommand.NotifyCanExecuteChanged();
        NotifyUndo();
    }

    // Clear live happened after the last schedule change, so Undo takes it back first.
    private bool _clearIsLatest;

    private bool CanUndo() => Document.CanUndo || CanUndoClearLive();

    private bool CanRedo() => Document.CanRedo;

    /// <summary>The Edit menu's Undo, naming what it takes back.</summary>
    public string UndoHeader =>
        (_clearIsLatest && CanUndoClearLive()) || (!Document.CanUndo && CanUndoClearLive()) ? Loc.F("_Undo: {0}", Loc.T("Clear live"))
        : Document.CanUndo ? Loc.F("_Undo: {0}", Document.UndoDescription)
        : Loc.T("_Undo");

    public string RedoHeader => Document.CanRedo ? Loc.F("_Redo: {0}", Document.RedoDescription) : Loc.T("_Redo");

    /// <summary>Takes back the last schedule change or Clear live, whichever came last.</summary>
    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
    {
        if ((_clearIsLatest || !Document.CanUndo) && CanUndoClearLive())
        {
            UndoClearLive();
            StatusText = Loc.F("Undone: {0}", Loc.T("Clear live"));
            return;
        }

        if (Document.Undo() is { } what)
        {
            AfterHistoryStep();
            StatusText = Loc.F("Undone: {0}", what);
        }
    }

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo()
    {
        if (Document.Redo() is { } what)
        {
            AfterHistoryStep();
            StatusText = Loc.F("Redone: {0}", what);
        }
    }

    // An undone add can take away the live item, like Remove: clear it when the options say so.
    private void AfterHistoryStep()
    {
        FollowLivePicture();
        if (Live.Item is { } live && !ScheduleItems.Contains(live) && _services.Settings.ClearLiveOnRemove)
        {
            LiveControl.Clear(remember: false);
        }

        if (SelectedScheduleItem is { } selected && !ScheduleItems.Contains(selected))
        {
            SelectedScheduleItem = ScheduleItems.FirstOrDefault();
        }
    }

    private void NotifyUndo()
    {
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(UndoHeader));
        OnPropertyChanged(nameof(RedoHeader));
    }

    [RelayCommand]
    private void ToggleProjector()
    {
        if (_projector is null)
        {
            return;
        }

        if (_projector.IsProjectorOpen)
        {
            _projector.HideProjector();
            IsProjectorOff = !_projector.IsProjectorOpen;
        }
        else if (_services.Settings.ProjectorScreen == Core.Settings.ScreenMatcher.None)
        {
            // Projector screen "None": showing it would do nothing, so say why.
            StatusText = Loc.T("The projector screen is set to None. Choose a screen in Tools > Options > Display.");
        }
        else
        {
            if (_clearedWhileOff && CanUndoClearLive())
            {
                UndoClearLive();
            }

            IsProjectorOff = false;
            _projector.ShowProjector();
        }

        IsProjectorOpen = _projector.IsProjectorOpen;

        // The toggle button flips itself when pressed; when nothing changed (no projector screen), say so
        // anyway, or the button would stay pressed with no projector showing.
        OnPropertyChanged(nameof(IsProjectorOpen));
    }

    // ---- Tools ----

    [RelayCommand]
    private async Task ShowOptionsAsync()
    {
        if (await _dialogs.ShowOptionsAsync())
        {
            await _services.SaveSettingsAsync();
            OnPropertyChanged(nameof(FadeMilliseconds));
            OnPropertyChanged(nameof(NoticePosition));
            ApplySoundSettings();
            _services.ApplyOnlineBibles();
            OnPropertyChanged(nameof(MinFontSize));
            OnPropertyChanged(nameof(MaxFontSize));
            OnPropertyChanged(nameof(StageShowChords));
            OnPropertyChanged(nameof(StageShowClock));
            OnPropertyChanged(nameof(StageShowTimers));
            OnPropertyChanged(nameof(StageLayout));
            OnPropertyChanged(nameof(StageShowLyrics));
            OnPropertyChanged(nameof(StageShowWholeNext));
            OnPropertyChanged(nameof(StageShowProjector));
            OnPropertyChanged(nameof(StageTextScale));
            OnPropertyChanged(nameof(LogoPath));
            OnPropertyChanged(nameof(LogoSizePercent));
            Output2.Refresh();
            if (!HasLogo())
            {
                LiveControl.IsLogoShown = false;
            }

            await ApplyRemoteSettingsAsync();
            await ApplyMcpSettingsAsync();
            await ApplyUsageRetentionAsync();
            await ApplyStandbySettingsAsync();
            RefreshPreview(Preview.SelectedIndex);
            _projector?.ApplyScreenSettings();
            IsProjectorOpen = _projector?.IsProjectorOpen ?? false;
            IsProjectorOff &= !IsProjectorOpen;
            Shortcuts.Load(_services.Settings);
            SettingsApplied?.Invoke(this, EventArgs.Empty);
        }
    }

    [RelayCommand]
    private async Task ShowThemesAsync()
    {
        await _dialogs.ShowThemesAsync();
        Output2.Refresh();
        RefreshPreview(Preview.SelectedIndex);
    }

    [RelayCommand]
    private async Task ImportQueleaAsync()
    {
        await _dialogs.ShowQueleaImportAsync();
        await Library.RefreshAsync();
        await _services.LoadBiblesAsync();
        Bible.SetBibles(_services.Bibles.All, _services.Settings.DefaultBible, _services.Settings.SecondBible, _services.Settings.MoreBibles);
        RefreshPreview(Preview.SelectedIndex);
        await RefreshMediaAsync();
    }

    // ---- AI service ----

    /// <summary>Reads a song from photos, scans or a PDF with the AI service, then opens it in the song editor.</summary>
    [RelayCommand]
    private async Task NewSongFromPicturesAsync()
    {
        if (await _ai.RequireAsync() is not { } ai || await _ai.ReadSongFromPicturesAsync(ai) is not { } read)
        {
            return;
        }

        var song = await _dialogs.EditSongAsync(read);
        if (song is not null)
        {
            await _services.Songs.SaveAsync(song);
            StatusText = Loc.F("Saved “{0}”.", song.Title);
        }
    }

    /// <summary>
    /// Builds a schedule from an order of service (a Word document or a text file) with the AI service. The
    /// schedule opens unsaved, with the AI's report of what it added and left out.
    /// </summary>
    [RelayCommand]
    private async Task NewScheduleFromOrderOfServiceAsync()
    {
        if (await _ai.RequireAsync() is not { } ai || !await ConfirmDiscardAsync() || await _ai.BuildScheduleAsync(ai) is not { } result)
        {
            return;
        }

        var report = result.Report.Length > 0 ? result.Report : Loc.T("The AI service gave no report.");
        if (result.Schedule is not { } schedule)
        {
            await _dialogs.ShowMessageAsync(Loc.T("No schedule was made"), report);
            return;
        }

        schedule.IsModified = true;
        Document.Replace(schedule);
        StatusText = schedule.Items.Count == 1 ? Loc.T("Made a schedule with 1 item. Check it, then save it.") : Loc.F("Made a schedule with {0} items. Check it, then save it.", schedule.Items.Count);

        // Shown above the schedule rather than in a message box, so it can be read while checking the items.
        ScheduleReport = report;
    }

    /// <summary>Reads plans from Planning Center; tests give it a fake server.</summary>
    public Import.Songs.PlanningCenterPlans PlanningCenter { get; set; } = new();

    [RelayCommand]
    private async Task NewScheduleFromPlanningCenterAsync()
    {
        if (!await ConfirmDiscardAsync()
            || await _dialogs.ChoosePlanAsync(PlanningCenter, _services.Settings.PlanningCenterApplicationId ?? string.Empty) is not { Choice: { } choice })
        {
            return;
        }

        _services.Settings.PlanningCenterApplicationId = choice.ApplicationId;
        await _services.SaveSettingsAsync();
        Import.Songs.PlanScheduleResult? result;
        try
        {
            result = await _dialogs.RunWithProgressAsync(Loc.T("New schedule from Planning Center"), Loc.T("Reading the plan..."), async (_, token) =>
                await Import.Songs.PlanSchedule.BuildAsync(await PlanningCenter.GetItemsAsync(choice.ApplicationId, choice.Secret, choice.Plan, token), _services.Songs, token));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            await _dialogs.ShowMessageAsync(Loc.T("The plan could not be read"), ex.Message);
            return;
        }

        if (result is null)
        {
            return;
        }

        result.Schedule.IsModified = true;
        Document.Replace(result.Schedule);
        StatusText = Loc.F("Made a schedule from “{0}” with {1} items. Check it, then save it.", choice.Plan.ToString(), result.Schedule.Items.Count);
        ScheduleReport = result.Report.Count > 0 ? string.Join(Environment.NewLine, result.Report) : null;
    }

    /// <summary>What a schedule item is called in a plan: its title, and for an announcement its text.</summary>
    public static Import.Songs.PlanItemToSend ForPlan(ScheduleItem item) =>
        new(item.Title, item is TextItem text ? text.Text : string.Empty);

    /// <summary>
    /// Adds the schedule's items that a Planning Center plan does not have yet to the end of that plan. Nothing in the
    /// plan is moved, changed or deleted, so the planners keep their order and times.
    /// </summary>
    [RelayCommand(CanExecute = nameof(HasScheduleItems))]
    private async Task SendScheduleToPlanningCenterAsync()
    {
        if (await _dialogs.ChoosePlanAsync(PlanningCenter, _services.Settings.PlanningCenterApplicationId ?? string.Empty, sending: true) is not { Choice: { } choice })
        {
            return;
        }

        _services.Settings.PlanningCenterApplicationId = choice.ApplicationId;
        await _services.SaveSettingsAsync();
        var items = ScheduleItems.Select(ForPlan).ToList();
        Import.Songs.PlanSendResult? result;
        try
        {
            result = await _dialogs.RunWithProgressAsync(Loc.T("Send schedule to Planning Center"), Loc.T("Sending the schedule..."), (_, token) =>
                PlanningCenter.SendAsync(choice.ApplicationId, choice.Secret, choice.Plan, items, token));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            await _dialogs.ShowMessageAsync(Loc.T("The schedule could not be sent"), ex.Message);
            return;
        }

        if (result is not null)
        {
            StatusText = Loc.F("Added {0} items to “{1}”; {2} were already in the plan.", result.Added.Count, choice.Plan.ToString(), result.AlreadyThere.Count);
        }
    }

    /// <summary>
    /// The AI's report on the schedule it made: what it added, guessed or left out. Shown above the schedule
    /// until it is closed or another schedule is opened.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasScheduleReport))]
    public partial string? ScheduleReport { get; private set; }

    public bool HasScheduleReport => ScheduleReport is not null;

    [RelayCommand]
    private void CloseScheduleReport() => ScheduleReport = null;

    [RelayCommand]
    private async Task ImportSongsAsync()
    {
        var count = await _dialogs.ShowSongImportAsync();
        if (count > 0)
        {
            await Library.RefreshAsync();
            StatusText = count == 1 ? Loc.T("Imported 1 song.") : Loc.F("Imported {0} songs.", count);
        }
    }

    /// <summary>
    /// The CCLI SongSelect search page for what is typed in the song search, or its start page. CCLI offers no search
    /// that other programs can use, so the search runs in the browser and the downloaded file is imported.
    /// </summary>
    public static Uri SongSelectSearch(string? query) =>
        string.IsNullOrWhiteSpace(query)
            ? new Uri("https://songselect.ccli.com/")
            : new Uri("https://songselect.ccli.com/search/results?search=" + Uri.EscapeDataString(query.Trim()));

    [RelayCommand]
    private async Task SearchSongSelectAsync()
    {
        try
        {
            await _dialogs.OpenWebPageAsync(SongSelectSearch(Library.SearchText));
            StatusText = Loc.T("Download the song from SongSelect as a lyrics file, then import it with File > Import songs from other programs.");
        }
        catch (InvalidOperationException ex)
        {
            await _dialogs.ShowMessageAsync(Loc.T("Search on SongSelect"), ex.Message);
        }
    }

    [RelayCommand]
    private async Task ImportQueleaScheduleAsync()
    {
        if (!await ConfirmDiscardAsync())
        {
            return;
        }

        var path = await _dialogs.OpenFileAsync(Loc.T("Import Quelea schedule"), QueleaScheduleFilter);
        if (path is not null)
        {
            await OpenScheduleFileAsync(path);
        }
    }

    private void OnErrorReported(string message) => ReportProblem(message);

    /// <summary>Unhooks from the shared services; the parts are disposed by <see cref="AppComposition"/>.</summary>
    public void Dispose()
    {
        ErrorHandling.Reported -= OnErrorReported;
        _portal.Sync.StatusChanged -= OnPortalStatusChanged;
        _portal.Sync.LibraryChanged -= OnPortalLibraryChanged;
        _goLiveTimer?.Stop();
        _healthTimer?.Stop();
        _standby?.Dispose();
        Music.Dispose();
        Recording.Dispose();
        Captions.Dispose();
        Scripture.Dispose();
        Singing.Dispose();
        _speech.Dispose();
        Stage.Dispose();
        Bible.Dispose();
        Library.Dispose();
    }
}

/// <summary>A translation of a song to show under its lyrics; <see cref="Name"/> is null for none.</summary>
public sealed record TranslationOption(string? Name, string Label)
{
    public override string ToString() => Label;
}

/// <summary>A schedule item that goes live by itself at a time of day.</summary>
public sealed record ScheduledGoLive(ScheduleItem Item, DateTime At);
