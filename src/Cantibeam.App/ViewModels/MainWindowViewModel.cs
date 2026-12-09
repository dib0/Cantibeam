using System.Collections.ObjectModel;
using Avalonia.Threading;
using Cantibeam.App.Services;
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
    private static readonly FileFilter ImageFilter = new(Loc.T("Images"), "*.png", "*.jpg", "*.jpeg", "*.bmp", "*.gif", "*.webp");
    private static readonly FileFilter HtmlFilter = new(Loc.T("Web page"), "*.html");
    private static readonly FileFilter VideoFilter = new(Loc.T("Videos"), "*.mp4", "*.mkv", "*.mov", "*.avi", "*.webm", "*.wmv", "*.m4v", "*.mpg", "*.mpeg");
    private static readonly FileFilter PresentationFilter = new(Loc.T("Presentations"), "*.pdf", "*.pptx", "*.ppt", "*.pps", "*.ppsx", "*.odp");
    private static readonly FileFilter AudioFilter = new(Loc.T("Audio"), "*.mp3", "*.wav", "*.ogg", "*.flac", "*.m4a", "*.aac", "*.wma", "*.opus");

    private readonly AppServices _services;
    private readonly IDialogService _dialogs;
    private IProjectorHost? _projector;
    private Schedule _schedule = new();

    public MainWindowViewModel(AppServices services, IDialogService dialogs)
    {
        _services = services;
        _dialogs = dialogs;
        Library = new SongLibraryViewModel(services.Songs);
        ErrorHandling.Reported += OnErrorReported;
        _services.Bibles.Changed += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            Bible.SetBibles(_services.Bibles.Bibles, _services.Settings.DefaultBible));
        UpdateTitle();
        _schedule.Items.CollectionChanged += (_, _) => OnScheduleChanged();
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
        Live.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SlideDeckViewModel.SelectedIndex))
            {
                OnPropertyChanged(nameof(LiveStatus));
            }
            else if (e.PropertyName is nameof(SlideDeckViewModel.CurrentSlide) or nameof(SlideDeckViewModel.Theme))
            {
                SyncPlayback();
            }
            else if (e.PropertyName == nameof(SlideDeckViewModel.Item))
            {
                LiveStartedAt = Live.Item is null ? null : DateTime.Now;
                NextSlideCommand.NotifyCanExecuteChanged();
                PreviousSlideCommand.NotifyCanExecuteChanged();
                ClearLiveCommand.NotifyCanExecuteChanged();
                if (Live.Item is not null)
                {
                    _clearedLive = null;
                }

                UndoClearLiveCommand.NotifyCanExecuteChanged();
                OnPropertyChanged(nameof(LiveStatus));
            }
        };
    }

    public AppServices Services => _services;

    public SongLibraryViewModel Library { get; }

    public BibleViewModel Bible { get; } = new();

    public ObservableCollection<ScheduleItem> ScheduleItems => _schedule.Items;

    public SlideDeckViewModel Preview { get; } = new();

    public SlideDeckViewModel Live { get; } = new();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveFromScheduleCommand), nameof(MoveUpCommand), nameof(MoveDownCommand), nameof(GoLiveCommand), nameof(EditScheduleItemCommand))]
    public partial ScheduleItem? SelectedScheduleItem { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LiveStatus))]
    public partial bool IsBlack { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LiveStatus))]
    public partial bool IsTextHidden { get; set; }

    /// <summary>The logo is shown instead of the live content; black and logo exclude each other.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LiveStatus))]
    public partial bool IsLogoShown { get; set; }

    public string? LogoPath => _services.Settings.LogoPath;

    public double LogoSizePercent => _services.Settings.LogoSizePercent;

    partial void OnIsBlackChanged(bool value)
    {
        if (value)
        {
            IsLogoShown = false;
        }
    }

    partial void OnIsLogoShownChanged(bool value)
    {
        if (value)
        {
            IsBlack = false;
        }
    }

    [ObservableProperty]
    public partial bool IsProjectorOpen { get; set; }

    /// <summary>When the live item went live; countdowns count from here.</summary>
    [ObservableProperty]
    public partial DateTime? LiveStartedAt { get; private set; }

    /// <summary>Notices scrolling over the projector.</summary>
    public NoticeBoard Notices { get; } = new();

    /// <summary>Plays the live video or audio.</summary>
    public MediaPlayback Playback { get; } = new();

    /// <summary>Plays the live theme's background video, silent and looping.</summary>
    public MediaPlayback BackgroundPlayback { get; } = new() { Loop = true, NoAudio = true };

    /// <summary>True while the live slide is a video or audio item: shows the playback controls.</summary>
    public bool IsLiveMedia => Live.CurrentSlide?.MediaPath is not null;

    /// <summary>Starts, switches or stops playback to match the live slide.</summary>
    private void SyncPlayback()
    {
        // The theme's video background plays behind text slides; pictures and videos cover it.
        if (Live.Theme is { BackgroundKind: BackgroundKind.Video, BackgroundPath: { } background }
            && Live.CurrentSlide is { ImagePath: null, VideoPath: null })
        {
            BackgroundPlayback.Play(background);
            if (BackgroundPlayback.UnavailableReason is { } problem)
            {
                StatusText = problem;
            }
        }
        else
        {
            BackgroundPlayback.Stop();
        }

        if (Live.CurrentSlide?.MediaPath is { } path)
        {
            Playback.Play(path);
            if (Playback.UnavailableReason is { } reason)
            {
                StatusText = reason;
            }
        }
        else
        {
            Playback.Stop();
        }

        OnPropertyChanged(nameof(IsLiveMedia));
    }

    // ---- AI assistants (MCP) ----

    private McpServerHost? _mcp;

    /// <summary>Starts, restarts or stops the MCP server for AI assistants to match the settings.</summary>
    public async Task ApplyMcpSettingsAsync()
    {
        var settings = _services.Settings;
        if (!settings.McpEnabled || string.IsNullOrWhiteSpace(settings.McpTokenValue))
        {
            if (_mcp is not null)
            {
                await _mcp.StopAsync();
            }

            return;
        }

        _mcp ??= new McpServerHost();
        var library = new CantibeamLibrary(_services.Paths, _services.Songs, () => Task.FromResult(_services.Bibles), () => _services.Settings);
        try
        {
            await _mcp.StartAsync(settings.McpPort, settings.McpTokenValue, library);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException)
        {
            StatusText = Loc.F("The connection for AI assistants could not start on port {0}: {1}", settings.McpPort, ex.Message);
        }
    }

    // ---- Lyrics page and remote control ----

    private RemoteServer? _remote;
    private DispatcherTimer? _remoteTimer;

    /// <summary>Where phones and tablets can open the lyrics page and remote; empty when off.</summary>
    [ObservableProperty]
    public partial string RemoteStatus { get; private set; } = string.Empty;

    /// <summary>The NDI source name while the projector picture is sent over NDI.</summary>
    [ObservableProperty]
    public partial string NdiStatus { get; set; } = string.Empty;

    private System.Security.Cryptography.X509Certificates.X509Certificate2? _remoteCertificate;

    /// <summary>The remote control's certificate when it is served over HTTPS (made the first time), or null.</summary>
    private System.Security.Cryptography.X509Certificates.X509Certificate2? RemoteCertificateFor(Core.Settings.AppSettings settings)
    {
        if (!settings.RemoteHttps)
        {
            return null;
        }

        return _remoteCertificate ??= RemoteCertificate.LoadOrCreate(_services.Paths.RemoteCertificateFile);
    }

    /// <summary>Starts, restarts or stops the web server to match the settings.</summary>
    public async Task ApplyRemoteSettingsAsync()
    {
        var settings = _services.Settings;
        if (!settings.RemoteEnabled)
        {
            _remoteTimer?.Stop();
            if (_remote is not null)
            {
                await _remote.StopAsync();
            }

            RemoteStatus = string.Empty;
            return;
        }

        _remote ??= new RemoteServer(command => Dispatcher.UIThread.InvokeAsync(() => ExecuteRemote(command)).GetTask());
        _remote.LyricsCustomHtml = settings.LyricsPageCustomHtml;
        try
        {
            await _remote.StartAsync(settings.RemotePort, settings.RemoteControlPort, settings.RemotePasswordHash, RemoteCertificateFor(settings));
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or System.Security.Cryptography.CryptographicException)
        {
            RemoteStatus = string.Empty;
            StatusText = Loc.F("The lyrics page and remote could not start on ports {0} and {1}: {2}", settings.RemotePort, settings.RemoteControlPort, ex.Message);
            return;
        }

        RemoteStatus = Loc.T("Lyrics:") + " " + string.Join("  ", _remote.Addresses)
            + (settings.RemotePasswordHash is null ? string.Empty : "   " + Loc.T("Remote:") + " " + string.Join("  ", _remote.RemoteAddresses));
        PublishRemoteState();
        if (_remoteTimer is null)
        {
            // Cheap to build; the server only wakes the pages when something actually changed.
            _remoteTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _remoteTimer.Tick += (_, _) => PublishRemoteState();
        }

        _remoteTimer.Start();
    }

    private void PublishRemoteState()
    {
        if (_remote is not { IsRunning: true } remote)
        {
            return;
        }

        remote.Publish(new
        {
            title = Live.Item?.Title,
            index = Live.SelectedIndex,
            isBlack = IsBlack,
            isTextHidden = IsTextHidden,
            isLogoShown = IsLogoShown,
            liveItem = Live.Item is { } live ? ScheduleItems.IndexOf(live) : -1,
            slides = Live.Slides.Select(s => new
            {
                label = s.Label,
                lines = s.Lines,
                chords = s.ChordLines,
                translation = s.TranslationLines,
            }),
            schedule = ScheduleItems.Select(i => new { title = i.Title, kind = KindName(i.Kind) }),
        });
    }

    private static string KindName(ScheduleItemKind kind) => kind switch
    {
        ScheduleItemKind.Song => Loc.T("Song"),
        ScheduleItemKind.BiblePassage => Loc.T("Bible"),
        ScheduleItemKind.Image => Loc.T("Picture"),
        ScheduleItemKind.ImageGroup => Loc.T("Pictures"),
        ScheduleItemKind.Video => Loc.T("Video"),
        ScheduleItemKind.Audio => Loc.T("Audio"),
        ScheduleItemKind.Presentation => Loc.T("Presentation"),
        ScheduleItemKind.Countdown => Loc.T("Countdown"),
        _ => Loc.T("Announcement"),
    };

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
            case "logo" when HasLogo():
                IsLogoShown = !IsLogoShown;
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
        }

        PublishRemoteState();
    }

    [RelayCommand]
    private void PlayPause() => Playback.TogglePause();

    [RelayCommand]
    private void StopPlayback() => Playback.Stop();

    [ObservableProperty]
    public partial string StatusText { get; set; } = Loc.T("Starting...");

    [ObservableProperty]
    public partial string WindowTitle { get; private set; } = "Cantibeam";

    public string LiveStatus =>
        IsBlack ? Loc.T("Screen is black") :
        IsLogoShown ? Loc.T("Logo shown") :
        IsTextHidden ? Loc.T("Text hidden") :
        Live.Item is null ? Loc.T("Nothing live") :
        Loc.F("Live: {0}  ({1}/{2})", Live.Title, Live.SelectedIndex + 1, Live.Slides.Count);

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
        Bible.SetBibles(_services.Bibles.Bibles, _services.Settings.DefaultBible);
        StatusText = Loc.F("Songs: {0}, Bibles: {1}", count, _services.Bibles.Bibles.Count) + (errors.Count > 0 ? " " + Loc.F("(Bible files that could not be read: {0})", errors.Count) : string.Empty);
        await ApplyRemoteSettingsAsync();
        await ApplyMcpSettingsAsync();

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
    }

    partial void OnSelectedScheduleItemChanged(ScheduleItem? value) => RefreshPreview();

    private void RefreshPreview(int index = 0)
    {
        var item = SelectedScheduleItem;
        Preview.Load(item, item?.BuildSlides(_services.Settings.ToSlideOptions()) ?? [], ThemeFor(item), index);
    }

    private Core.Themes.Theme ThemeFor(ScheduleItem? item) =>
        _services.ResolveTheme(item is BiblePassageItem, item?.ThemeName, (item as SongItem)?.Song.ThemeName);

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
            case TextItem text when await _dialogs.EditAnnouncementAsync(text.Title, text.Text) is { } edited:
                text.Name = string.IsNullOrWhiteSpace(edited.Title) ? Loc.T("Announcement") : edited.Title.Trim();
                text.Text = edited.Text;
                OnItemEdited(text);
                break;
            case CountdownItem countdown when await _dialogs.EditCountdownAsync(countdown.Title, countdown.Spec) is { } edited:
                countdown.Name = edited.ResolvedTitle;
                countdown.Spec = edited.ToSpec();
                OnItemEdited(countdown);
                break;
        }
    }

    private bool IsEditableSelected() => SelectedScheduleItem is SongItem or TextItem or CountdownItem;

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

        RefreshPreview(Preview.SelectedIndex);
        if (ReferenceEquals(Live.Item, item))
        {
            Live.Load(item, item.BuildSlides(_services.Settings.ToSlideOptions()), ThemeFor(item), Live.SelectedIndex);
        }

        MarkModified();
    }

    private async Task EditScheduleSongAsync(SongItem item)
    {
        // A schedule file keeps the song's database id, but a schedule from another computer refers to
        // another database: only trust the id when the stored song is the same song, otherwise an edit
        // could overwrite an unrelated song. An unknown song is saved as a new one and linked to the item.
        var stored = item.Song.Id > 0 ? await _services.Songs.GetAsync(item.Song.Id) : null;
        if (stored is not null && !string.Equals(stored.Title.Trim(), item.Song.Title.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            stored = null;
        }

        var song = stored ?? item.Song.Clone();
        if (stored is null)
        {
            song.Id = 0;
        }

        await EditSongAsync(song, item);
    }

    private async Task EditSongAsync(Song song, SongItem? origin = null)
    {
        var originalId = song.Id;
        var originalTitle = song.Title.Trim();
        var edited = await _dialogs.EditSongAsync(song);
        if (edited is null)
        {
            return;
        }

        await _services.Songs.SaveAsync(edited);

        // Other schedule items with this song follow the edit. A schedule from another computer refers to
        // another database, so the id alone could name a different song (perhaps the live one): the item
        // must also have the title the song had before this edit. A new song matches nothing.
        var updated = ScheduleItems.OfType<SongItem>()
            .Where(i => ReferenceEquals(i, origin) || (originalId > 0 && i.Song.Id == originalId && string.Equals(i.Song.Title.Trim(), originalTitle, StringComparison.OrdinalIgnoreCase)))
            .ToHashSet();
        if (origin is not null)
        {
            updated.Add(origin);
        }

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
            Live.Load(live, live.BuildSlides(_services.Settings.ToSlideOptions()), ThemeFor(live), Live.SelectedIndex);
        }

        StatusText = Loc.F("Saved “{0}”.", edited.Title);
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

        var invalid = Path.GetInvalidFileNameChars();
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
            AddItem(new BiblePassageItem(passage.Reference, passage.BibleName, passage.Verses));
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
    private async Task AddAnnouncementAsync()
    {
        if (await _dialogs.EditAnnouncementAsync(Loc.T("Announcement"), string.Empty) is { } edited)
        {
            AddItem(new TextItem(string.IsNullOrWhiteSpace(edited.Title) ? Loc.T("Announcement") : edited.Title.Trim(), edited.Text));
        }
    }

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
        ScheduleItems.Insert(index, item);
        SelectedScheduleItem = item;
        MarkModified();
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
        PrintScheduleSongsCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(IsScheduleEmpty));
        PreparePresentations();
    }

    private readonly HashSet<PresentationItem> _preparing = [];

    /// <summary>Renders the pages of presentations that were added or opened, in the background.</summary>
    private void PreparePresentations()
    {
        foreach (var item in ScheduleItems.OfType<PresentationItem>())
        {
            if (item.Pages.Count == 0 && item.Problem is null && _preparing.Add(item))
            {
                _ = PreparePresentationAsync(item);
            }
        }
    }

    private async Task PreparePresentationAsync(PresentationItem item)
    {
        try
        {
            item.Pages = await _services.Presentations.PrepareAsync(item.Path);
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
            StatusText = $"{item.Title}: {problem}";
        }

        // Show the pages wherever the item is already on screen.
        if (ReferenceEquals(SelectedScheduleItem, item))
        {
            RefreshPreview(0);
        }

        if (ReferenceEquals(Live.Item, item))
        {
            Live.Load(item, item.BuildSlides(_services.Settings.ToSlideOptions()), ThemeFor(item), 0);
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
        ScheduleItems.Remove(item);
        if (ReferenceEquals(Live.Item, item) && _services.Settings.ClearLiveOnRemove)
        {
            Live.Clear();
            OnPropertyChanged(nameof(LiveStatus));
        }

        SelectedScheduleItem = ScheduleItems.Count == 0 ? null : ScheduleItems[Math.Min(index, ScheduleItems.Count - 1)];
        MarkModified();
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

        var index = ScheduleItems.IndexOf(item);
        var target = index + delta;
        if (target < 0 || target >= ScheduleItems.Count)
        {
            return;
        }

        ScheduleItems.Move(index, target);
        SelectedScheduleItem = item;
        MarkModified();
    }

    public void MoveItem(ScheduleItem item, int newIndex)
    {
        var index = ScheduleItems.IndexOf(item);
        if (index < 0 || newIndex < 0 || newIndex >= ScheduleItems.Count || index == newIndex)
        {
            return;
        }

        ScheduleItems.Move(index, newIndex);
        SelectedScheduleItem = item;
        MarkModified();
    }

    [RelayCommand]
    private async Task NewScheduleAsync()
    {
        if (!await ConfirmDiscardAsync())
        {
            return;
        }

        SetSchedule(new Schedule());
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
            if (path.EndsWith(".qsch", StringComparison.OrdinalIgnoreCase))
            {
                var (schedule, warnings) = await QueleaScheduleReader.ReadAsync(path, _services.Paths.EmbeddedMediaDirectory);
                SetSchedule(schedule);
                StatusText = (schedule.Items.Count == 1 ? Loc.T("Imported a Quelea schedule with 1 item.") : Loc.F("Imported Quelea schedule with {0} items.", schedule.Items.Count))
                    + (warnings.Count switch { 0 => string.Empty, 1 => " " + Loc.T("1 item skipped."), _ => " " + Loc.F("{0} items skipped.", warnings.Count) });
            }
            else
            {
                SetSchedule(await ScheduleFile.LoadAsync(path, _services.Paths.EmbeddedMediaDirectory));
                StatusText = Loc.F("Opened {0}.", Path.GetFileName(path));
            }

            _services.Settings.LastScheduleDirectory = Path.GetDirectoryName(path);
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
        if (_schedule.FilePath is { } path && path.EndsWith(ScheduleFile.Extension, StringComparison.OrdinalIgnoreCase))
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
            await ScheduleFile.SaveAsync(_schedule, path, embedMedia: true);
            UpdateTitle();
            StatusText = Loc.F("Saved {0}.", Path.GetFileName(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await _dialogs.ShowMessageAsync(Loc.T("Could not save schedule"), ex.Message);
        }
    }

    public async Task<bool> ConfirmDiscardAsync() =>
        !_schedule.IsModified || ScheduleItems.Count == 0
        || await _dialogs.ConfirmAsync(Loc.T("Unsaved schedule"), Loc.T("The current schedule has unsaved changes. Discard them?"), Loc.T("Discard"));

    private void SetSchedule(Schedule schedule)
    {
        _schedule = schedule;

        // The live item went with the old schedule: treat it like a removed item.
        if (Live.Item is { } live && !schedule.Items.Contains(live) && _services.Settings.ClearLiveOnRemove)
        {
            Live.Clear();
            OnPropertyChanged(nameof(LiveStatus));
        }

        _schedule.Items.CollectionChanged += (_, _) => OnScheduleChanged();
        OnPropertyChanged(nameof(ScheduleItems));
        OnScheduleChanged();
        SelectedScheduleItem = ScheduleItems.FirstOrDefault();
        UpdateTitle();
    }

    private void MarkModified()
    {
        _schedule.IsModified = true;
        UpdateTitle();
    }

    private void UpdateTitle()
    {
        WindowTitle = "Cantibeam - " + (_schedule.FilePath is { } p ? Path.GetFileNameWithoutExtension(p) : Loc.T("Untitled schedule")) + (_schedule.IsModified ? " *" : string.Empty);
        QueueRecoveryCopy();
    }

    // ---- Crash recovery ----

    private static readonly TimeSpan RecoveryDelay = TimeSpan.FromSeconds(1);
    private int _recoveryVersion;

    /// <summary>
    /// Keeps a copy of the schedule while it has unsaved changes, a moment after the last change, so a
    /// burst of changes (a drag, an import) is written once.
    /// </summary>
    private void QueueRecoveryCopy()
    {
        var version = ++_recoveryVersion;
        _ = WriteRecoveryCopyAsync(version);
    }

    private async Task WriteRecoveryCopyAsync(int version)
    {
        await Task.Delay(RecoveryDelay);
        if (version != _recoveryVersion)
        {
            return;
        }

        try
        {
            await _services.Recovery.SaveScheduleAsync(_schedule);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A copy that cannot be written must never get in the way of the service.
        }
    }

    /// <summary>After a crash: offers the schedule and the song that were being worked on.</summary>
    private async Task OfferRecoveryAsync()
    {
        var leftovers = _services.Recovery.FindLeftovers();
        if (leftovers.Count == 0)
        {
            return;
        }

        var latest = leftovers[0];
        try
        {
            if (latest.HasSchedule)
            {
                var name = latest.ScheduleName ?? Loc.T("Untitled schedule");
                var message = Loc.F("Cantibeam did not close properly. The schedule “{0}” had changes that were not saved (last change {1:t} on {1:d}, items: {2}). Restore it?", name, latest.SavedAt.LocalDateTime, latest.ItemCount);
                if (await _dialogs.ConfirmAsync(Loc.T("Restore unsaved work"), message, Loc.T("Restore"))
                    && await _services.Recovery.LoadScheduleAsync(latest, _services.Paths.EmbeddedMediaDirectory) is { } schedule)
                {
                    SetSchedule(schedule);
                    StatusText = Loc.T("The unsaved schedule was restored. Save it to keep it.");
                }
            }

            if (latest.HasSongDraft && _services.Recovery.LoadSongDraft(latest) is { } draft)
            {
                var title = draft.Title.Length > 0 ? draft.Title : Loc.T("Untitled");
                if (await _dialogs.ConfirmAsync(Loc.T("Restore unsaved work"), Loc.F("The song “{0}” was being edited when Cantibeam stopped. Open it in the song editor with those changes?", title), Loc.T("Restore")))
                {
                    await EditSongAsync(draft);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            await _dialogs.ShowMessageAsync(Loc.T("Restore unsaved work"), Loc.F("The unsaved work could not be restored: {0}", ex.Message));
        }
        finally
        {
            // Offered once: whatever was not restored now, is not offered again.
            foreach (var session in leftovers)
            {
                _services.Recovery.Discard(session.Id);
            }
        }
    }

    // ---- Live ----

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void GoLive()
    {
        if (SelectedScheduleItem is not { } item)
        {
            return;
        }

        Live.Load(item, Preview.Slides.ToArray(), Preview.Theme, Math.Max(0, Preview.SelectedIndex));
        IsBlack = false;
        IsLogoShown = false;
        OnPropertyChanged(nameof(LiveStatus));
        if (!IsProjectorOpen)
        {
            _projector?.ShowProjector();
            IsProjectorOpen = _projector?.IsProjectorOpen ?? false;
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
                SelectedScheduleItem = ScheduleItems[index + 1];
                GoLive();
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
                Live.Load(SelectedScheduleItem, Preview.Slides.ToArray(), Preview.Theme, Preview.Slides.Count - 1);
                OnPropertyChanged(nameof(LiveStatus));
            }
        }
    }

    [RelayCommand]
    private void ToggleBlack() => IsBlack = !IsBlack;

    [RelayCommand]
    private void ToggleHideText() => IsTextHidden = !IsTextHidden;

    private bool HasLogo() => !string.IsNullOrEmpty(LogoPath) && File.Exists(LogoPath);

    /// <summary>Shows or hides the logo; the first time, asks for the picture.</summary>
    [RelayCommand]
    private async Task ToggleLogoAsync()
    {
        if (!IsLogoShown && !HasLogo())
        {
            if (await _dialogs.OpenFileAsync(Loc.T("Choose the logo"), ImageFilter) is not { } path)
            {
                IsLogoShown = false;
                OnPropertyChanged(nameof(IsLogoShown));
                return;
            }

            _services.Settings.LogoPath = path;
            await _services.SaveSettingsAsync();
            OnPropertyChanged(nameof(LogoPath));
        }

        if (!IsLogoShown && LogoPath is { } logo)
        {
            // Load the picture before showing it: otherwise the first time shows black until a repaint.
            await ImageCache.GetAsync(logo);
        }

        IsLogoShown = !IsLogoShown;
    }

    // What was live before Clear live, so a clear by mistake can be undone.
    private (ScheduleItem Item, Slide[] Slides, Theme? Theme, int Index)? _clearedLive;

    [RelayCommand(CanExecute = nameof(IsLive))]
    private void ClearLive()
    {
        if (Live.Item is { } item)
        {
            _clearedLive = (item, Live.Slides.ToArray(), Live.Theme, Live.SelectedIndex);
        }

        Live.Clear();
        OnPropertyChanged(nameof(LiveStatus));
        UndoClearLiveCommand.NotifyCanExecuteChanged();
        if (_clearedLive is not null)
        {
            StatusText = Loc.T("Live cleared. Press Ctrl+Z to put it back.");
        }
    }

    private bool CanUndoClearLive() => _clearedLive is { } cleared && Live.Item is null && ScheduleItems.Contains(cleared.Item);

    /// <summary>Puts back what Clear live took off, at the same slide, unless something else went live since.</summary>
    [RelayCommand(CanExecute = nameof(CanUndoClearLive))]
    private void UndoClearLive()
    {
        if (!CanUndoClearLive() || _clearedLive is not { } cleared)
        {
            return;
        }

        _clearedLive = null;
        Live.Load(cleared.Item, cleared.Slides, cleared.Theme, cleared.Index);
        OnPropertyChanged(nameof(LiveStatus));
        UndoClearLiveCommand.NotifyCanExecuteChanged();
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
        }
        else if (_services.Settings.ProjectorScreen == -2)
        {
            // Projector screen "None": showing it would do nothing, so say why.
            StatusText = Loc.T("The projector screen is set to None. Choose a screen in Tools > Options > Display.");
        }
        else
        {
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
            OnPropertyChanged(nameof(MinFontSize));
            OnPropertyChanged(nameof(MaxFontSize));
            OnPropertyChanged(nameof(StageShowChords));
            OnPropertyChanged(nameof(LogoPath));
            OnPropertyChanged(nameof(LogoSizePercent));
            if (!HasLogo())
            {
                IsLogoShown = false;
            }

            await ApplyRemoteSettingsAsync();
            await ApplyMcpSettingsAsync();
            RefreshPreview(Preview.SelectedIndex);
            _projector?.ApplyScreenSettings();
            IsProjectorOpen = _projector?.IsProjectorOpen ?? false;
        }
    }

    [RelayCommand]
    private async Task ShowThemesAsync()
    {
        await _dialogs.ShowThemesAsync();
        RefreshPreview(Preview.SelectedIndex);
    }

    [RelayCommand]
    private async Task ImportQueleaAsync()
    {
        await _dialogs.ShowQueleaImportAsync();
        await Library.RefreshAsync();
        await _services.LoadBiblesAsync();
        Bible.SetBibles(_services.Bibles.Bibles, _services.Settings.DefaultBible);
        RefreshPreview(Preview.SelectedIndex);
        await RefreshMediaAsync();
    }

    // ---- AI service ----

    /// <summary>The AI service from the options, or null after telling the user to set one up.</summary>
    private async Task<Core.Ai.AiConfig?> RequireAiAsync()
    {
        if (_services.Settings.ToAiConfig() is { } config)
        {
            return config;
        }

        await _dialogs.ShowMessageAsync(Loc.T("No AI service"), Loc.T("Choose an AI service and enter its API key in Tools > Options > AI first."));
        return null;
    }

    /// <summary>Reads a song from photos, scans or a PDF with the AI service, then opens it in the song editor.</summary>
    [RelayCommand]
    private async Task NewSongFromPicturesAsync()
    {
        if (await RequireAiAsync() is not { } ai)
        {
            return;
        }

        var paths = await _dialogs.OpenFilesAsync(Loc.F("Choose photos, scans or a PDF of the song (the first {0} pages are read)", Core.Ai.SongReader.MaxImages),
            new FileFilter(Loc.T("Pictures and PDF files"), [.. Cantibeam.App.Services.AiImages.PictureExtensions, "*.pdf"]));
        if (paths.Count == 0)
        {
            return;
        }

        Song? read;
        try
        {
            read = await _dialogs.RunWithProgressAsync(Loc.T("Reading the song"), Loc.T("Preparing the pictures..."), async (step, token) =>
            {
                var images = await Cantibeam.App.Services.AiImages.LoadAsync(paths, token);
                step(Loc.F("Pictures sent to the AI service: {0}. Waiting for the answer...", images.Count));
                return await Core.Ai.SongReader.ReadAsync(ai, images, token);
            });
        }
        catch (Core.Ai.AiException ex)
        {
            await _dialogs.ShowMessageAsync(Loc.T("The song could not be read"), ex.Message);
            return;
        }

        if (read is null)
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
        if (await RequireAiAsync() is not { } ai || !await ConfirmDiscardAsync())
        {
            return;
        }

        var path = await _dialogs.OpenFileAsync(Loc.T("Choose the order of service"), new FileFilter(Loc.T("Word documents and text files"), "*.docx", "*.txt"));
        if (path is null)
        {
            return;
        }

        var library = new CantibeamLibrary(_services.Paths, _services.Songs, () => Task.FromResult(_services.Bibles), () => _services.Settings);
        var language = Loc.Languages.FirstOrDefault(l => l.Code == Loc.Current)?.Name ?? "English";
        AssistantResult? result;
        try
        {
            result = await _dialogs.RunWithProgressAsync(Loc.T("Making the schedule"), Loc.T("Reading the order of service..."), async (step, token) =>
            {
                var text = string.Equals(Path.GetExtension(path), ".docx", StringComparison.OrdinalIgnoreCase)
                    ? await WordDocumentReader.ReadAsync(path, token)
                    : await File.ReadAllTextAsync(path, token);
                if (string.IsNullOrWhiteSpace(text))
                {
                    throw new Core.Ai.AiException(Loc.T("The order of service is empty."));
                }

                step(Loc.T("Asking the AI service..."));
                var progress = new Progress<AssistantStep>(s => step(DescribeStep(s)));
                return await ScheduleAssistant.BuildAsync(ai, library, text, language, progress, token);
            });
        }
        catch (Core.Ai.AiException ex)
        {
            await _dialogs.ShowMessageAsync(Loc.T("The schedule could not be made"), ex.Message);
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Xml.XmlException)
        {
            await _dialogs.ShowMessageAsync(Loc.T("The order of service could not be read"), ex.Message);
            return;
        }

        if (result is null)
        {
            return;
        }

        if (result.Schedule is { } schedule)
        {
            schedule.IsModified = true;
            SetSchedule(schedule);
            StatusText = schedule.Items.Count == 1 ? Loc.T("Made a schedule with 1 item. Check it, then save it.") : Loc.F("Made a schedule with {0} items. Check it, then save it.", schedule.Items.Count);
        }

        var report = result.Report.Length > 0 ? result.Report : Loc.T("The AI service gave no report.");
        await _dialogs.ShowMessageAsync(result.Schedule is null ? Loc.T("No schedule was made") : Loc.T("Schedule made"), report);
    }

    private static string DescribeStep(AssistantStep step) => step.Tool switch
    {
        "search_songs" => Loc.F("Searching the songs for “{0}”", step.Detail),
        "get_song" => Loc.F("Checking song {0}", step.Detail),
        "get_bible_passage" => Loc.F("Looking up {0}", step.Detail),
        "list_bibles" => Loc.T("Listing the Bibles"),
        "list_themes" => Loc.T("Listing the themes"),
        "create_schedule" => Loc.F("Making the schedule (items: {0})", step.Detail),
        _ => step.Tool,
    };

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

    private void OnErrorReported(string message) => StatusText = message;

    public void Dispose()
    {
        ErrorHandling.Reported -= OnErrorReported;
        Library.Dispose();
        Playback.Dispose();
        BackgroundPlayback.Dispose();
        _remoteTimer?.Stop();
        _remote?.StopAsync();
        _remote?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _remoteCertificate?.Dispose();
        _mcp?.StopAsync();
        _mcp?.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}
