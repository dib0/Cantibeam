using System.Collections.ObjectModel;
using Cantibeam.Core.Bible;
using Cantibeam.Core.Lyrics;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;
using Cantibeam.Portal.Infrastructure;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Library;
using Cantibeam.Portal.Services.Planning;
using Cantibeam.Portal.Services.Storage;
using Cantibeam.Sync.Contracts;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.Portal.ViewModels;

/// <summary>
/// One schedule: read by everyone, edited by one person at a time. Entering edit mode takes the edit lock; the
/// page renews it every <see cref="RenewInterval"/> while open, saves each change a moment after it is made
/// (<see cref="AutosaveAsync"/>), and gives the lock up when the user is done, undoes the changes or leaves.
/// </summary>
public sealed partial class ScheduleEditorViewModel(CurrentUser user, ScheduleService schedules, SongLibraryService songs, LibraryService library, NoteService notes, SharingService sharing, RoleService roles, AvailabilityService availability, ProposalService proposals) : ViewModelBase(user)
{
    /// <summary>How often an open editor renews its lock (the lock itself lasts two minutes).</summary>
    public static readonly TimeSpan RenewInterval = TimeSpan.FromSeconds(30);

    private Guid _id;
    private int _version;

    // Counts changes, so a change made while an autosave was on its way is not taken as saved.
    private int _changeCount;

    // The schedule as it was when editing started, for undoing every change; and whether anything was saved since.
    private UnsavedVersion? _start;
    private bool _savedSinceStart;

    /// <summary>When the changes were last saved while editing; null when nothing was saved yet.</summary>
    [ObservableProperty]
    public partial DateTimeOffset? SavedAt { get; set; }

    /// <summary>True while an autosave is on its way.</summary>
    [ObservableProperty]
    public partial bool IsSaving { get; set; }

    // Bibles read for passages, by file name, so adding several passages reads each file once.
    private readonly Dictionary<string, Bible> _bibles = new(StringComparer.OrdinalIgnoreCase);

    [ObservableProperty]
    public partial ScheduleDetail? Schedule { get; set; }

    /// <summary>True while the user holds the lock and may change the schedule.</summary>
    [ObservableProperty]
    public partial bool IsEditing { get; set; }

    /// <summary>True when there are changes not saved yet.</summary>
    [ObservableProperty]
    public partial bool HasChanges { get; set; }

    [ObservableProperty]
    public partial DateOnly Date { get; set; }

    [ObservableProperty]
    public partial string Title { get; set; } = string.Empty;

    [ObservableProperty]
    public partial ScheduleStatus ScheduleState { get; set; }

    /// <summary>The items while editing (a copy of the schedule's).</summary>
    public ObservableCollection<ScheduleItem> Items { get; } = [];

    /// <summary>Songs found by <see cref="SearchSongsAsync"/>.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<SongListItem> SongResults { get; set; } = [];

    /// <summary>Whether the organisation has an AI service, so songs can be suggested for a theme.</summary>
    [ObservableProperty]
    public partial bool CanSuggestSongs { get; set; }

    /// <summary>True while the AI service is choosing songs.</summary>
    [ObservableProperty]
    public partial bool IsSuggesting { get; set; }

    /// <summary>Why the AI service gave no songs, translated; null when it did.</summary>
    [ObservableProperty]
    public partial string? SuggestionError { get; set; }

    /// <summary>The songs the AI service chose for a theme; null before it was asked.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<SuggestedSong>? SongSuggestions { get; set; }

    /// <summary>The text of the last song search, so the page can say when nothing was found; null before any search.</summary>
    [ObservableProperty]
    public partial string? SearchedQuery { get; set; }

    /// <summary>The found song whose lyrics are shown for a quick check before adding it; null when none.</summary>
    [ObservableProperty]
    public partial Song? PreviewSong { get; set; }

    /// <summary>The Bible files in the library, for Bible passages; empty until <see cref="LoadBiblesAsync"/>.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> Bibles { get; set; } = [];

    /// <summary>The library id of <see cref="PreviewSong"/>.</summary>
    public Guid? PreviewSongId { get; private set; }

    public Task LoadAsync(Guid scheduleId)
    {
        _id = scheduleId;
        return RunAsync(async id =>
        {
            Show(await schedules.GetAsync(id, scheduleId).ConfigureAwait(false));
            await LoadLibrarySongsAsync(id).ConfigureAwait(false);
            StandardPresentations = await library.ListPresentationsAsync(id).ConfigureAwait(false);
            CanSuggestSongs = await songs.HasAiAsync(id).ConfigureAwait(false);
            Comments = await notes.ListCommentsAsync(id, scheduleId).ConfigureAwait(false);
            ShareLink = await sharing.ShareLinkAsync(id, scheduleId).ConfigureAwait(false);
            Roles = await roles.ListAsync(id, scheduleId).ConfigureAwait(false);
            People = await roles.PeopleAsync(id).ConfigureAwait(false);
            Proposals = await proposals.ListAsync(id, scheduleId).ConfigureAwait(false);
            Away = Schedule is { } shown ? await availability.AwayOnAsync(id, shown.Date).ConfigureAwait(false) : Away;
        });
    }

    /// <summary>The members who noted that they are away on the day of this service.</summary>
    [ObservableProperty]
    public partial IReadOnlySet<Guid> Away { get; set; } = new HashSet<Guid>();

    /// <summary>The songs members proposed for this service.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<ProposalView> Proposals { get; set; } = [];

    /// <summary>The user says yes or no to a task of theirs.</summary>
    public Task<bool> AnswerRoleAsync(Guid roleId, bool accepted) => RunAsync(async id =>
    {
        await roles.AnswerAsync(id, roleId, accepted).ConfigureAwait(false);
        Roles = await roles.ListAsync(id, _id).ConfigureAwait(false);
    });

    /// <summary>Adds a proposed song to the schedule (while editing); the proposal then goes.</summary>
    public async Task<bool> AcceptProposalAsync(ProposalView proposal)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        if (!IsEditing)
        {
            return false;
        }

        var count = Items.Count;
        await AddSongAsync(proposal.SongId).ConfigureAwait(false);
        return Items.Count > count && await RemoveProposalAsync(proposal.Id).ConfigureAwait(false);
    }

    /// <summary>Sets a proposal aside.</summary>
    public Task<bool> RemoveProposalAsync(Guid proposalId) => RunAsync(async id =>
    {
        await proposals.RemoveAsync(id, proposalId).ConfigureAwait(false);
        Proposals = await proposals.ListAsync(id, _id).ConfigureAwait(false);
    });

    // The library's current version of each song in the schedule, by its library id.
    private Dictionary<Guid, Song> _librarySongs = [];

    private async Task LoadLibrarySongsAsync(Guid userId)
    {
        var ids = Items.OfType<SongItem>().Select(s => s.Song.SyncId).Where(g => g != Guid.Empty).ToHashSet();
        _librarySongs = new(await songs.GetManyAsync(userId, ids).ConfigureAwait(false));
    }

    /// <summary>True when the song of this item is in the library, so a change can be made there too.</summary>
    public bool IsInLibrary(ScheduleItem item) => item is SongItem { Song: var copy } && _librarySongs.ContainsKey(copy.SyncId);

    /// <summary>
    /// The library's version of a song in the schedule when it differs from the copy in the schedule (the song was
    /// corrected in the library after it was added, or its lyrics were changed for this service); null otherwise.
    /// </summary>
    public Song? DifferentInLibrary(ScheduleItem item) =>
        item is SongItem { Song: var copy } && copy.SyncId != Guid.Empty && _librarySongs.TryGetValue(copy.SyncId, out var library) && !library.HasSameContent(copy)
            ? library
            : null;

    /// <summary>Replaces a song's copy in the schedule with the library's version, keeping its translation and theme.</summary>
    public bool UpdateFromLibrary(ScheduleItem item)
    {
        if (!IsEditing || DifferentInLibrary(item) is not { } library || Items.IndexOf(item) is var index && index < 0)
        {
            return false;
        }

        Replace(index, new SongItem(library) { Translation = ((SongItem)item).Translation, Verses = ((SongItem)item).Verses, SheetMusic = ((SongItem)item).SheetMusic, ShowSheetMusic = ((SongItem)item).ShowSheetMusic });
        return true;
    }

    /// <summary>
    /// The standard presentations of the library (Bibles &amp; media), by name: PowerPoint and PDF files that are shown
    /// again and again. A schedule takes a copy of one.
    /// </summary>
    [ObservableProperty]
    public partial IReadOnlyList<LibraryFileDto> StandardPresentations { get; set; } = [];

    // The content hash of each file of the schedule, by its id: as the schedule had them when it was opened, and of
    // the copies of standard presentations taken since.
    private readonly Dictionary<Guid, string> _fileHashes = [];

    /// <summary>
    /// The standard presentation that has the file name of this presentation; null when there is none. A standard
    /// presentation that was replaced by a file of the other kind (a PDF for a PowerPoint file) is still the one.
    /// </summary>
    public LibraryFileDto? StandardOf(ScheduleItem item) => item is PresentationItem presentation
        ? StandardPresentations.FirstOrDefault(s => s.Name == LibraryPath.PresentationsFolder + "/" + presentation.FileName)
            ?? StandardPresentations.FirstOrDefault(s => string.Equals(Path.GetFileNameWithoutExtension(s.Name), Path.GetFileNameWithoutExtension(presentation.FileName), StringComparison.OrdinalIgnoreCase))
        : null;

    /// <summary>
    /// The standard presentation of this item's name when its content is not the schedule's (it was replaced in the
    /// library after the schedule took its copy, or the schedule has its own version); null otherwise.
    /// </summary>
    public LibraryFileDto? DifferentStandard(ScheduleItem item) =>
        StandardOf(item) is { } standard && item is PresentationItem presentation && OrganisationFiles.FileIdOf(presentation.Path) is { } file
        && _fileHashes.TryGetValue(file, out var hash) && hash.Length > 0 && hash != standard.Sha256
            ? standard
            : null;

    /// <summary>True for a presentation that can be made a standard presentation: one that is not the standard one already.</summary>
    public bool CanBeStandard(ScheduleItem item) =>
        item is PresentationItem presentation && OrganisationFiles.FileIdOf(presentation.Path) is not null
        && (StandardOf(item) is null || DifferentStandard(item) is not null);

    /// <summary>Adds a copy of a standard presentation to the schedule.</summary>
    public async Task<bool> AddStandardPresentationAsync(LibraryFileDto standard)
    {
        ArgumentNullException.ThrowIfNull(standard);
        return IsEditing && await RunAsync(async id => Add(await CopyOfAsync(id, standard).ConfigureAwait(false))).ConfigureAwait(false) && Error is null;
    }

    /// <summary>
    /// Gives a presentation in the schedule the standard presentation's current file, keeping its place, its name
    /// and its settings.
    /// </summary>
    public async Task<bool> UseStandardAsync(ScheduleItem item)
    {
        if (!IsEditing || DifferentStandard(item) is not { } standard || item is not PresentationItem old)
        {
            return false;
        }

        var replaced = false;
        await RunAsync(async id =>
        {
            var copy = await CopyOfAsync(id, standard).ConfigureAwait(false);
            if (Items.IndexOf(item) is var index && index < 0)
            {
                return; // Taken out of the schedule while the copy was made.
            }

            // The same item with the new file: written out and read back, so nothing it holds is forgotten.
            var json = ScheduleFile.ItemsToJson([old], path => path == old.Path ? copy.Path : path);
            Replace(index, ScheduleFile.ItemsFromJson(json, path => path).Single());
            replaced = true;
        }).ConfigureAwait(false);
        return replaced;
    }

    /// <summary>
    /// Makes a presentation of the schedule a standard presentation, in the place of a standard presentation of the
    /// same name: the way to keep a presentation for later services, and to replace one that changed.
    /// </summary>
    public async Task<bool> SaveAsStandardAsync(ScheduleItem item)
    {
        if (item is not PresentationItem presentation || OrganisationFiles.FileIdOf(presentation.Path) is not { } file)
        {
            return false;
        }

        return await RunAsync(async id =>
        {
            var saved = await library.SaveAsStandardAsync(id, _id, file).ConfigureAwait(false);
            _fileHashes[file] = saved.Sha256;
            StandardPresentations = await library.ListPresentationsAsync(id).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    private async Task<PresentationItem> CopyOfAsync(Guid userId, LibraryFileDto standard)
    {
        var copy = await schedules.AddStandardPresentationAsync(userId, _id, standard.Name).ConfigureAwait(false) as PresentationItem
            ?? throw new PortalException(PortalErrorKind.Invalid, "Choose a PowerPoint or PDF file.");
        if (OrganisationFiles.FileIdOf(copy.Path) is { } file)
        {
            _fileHashes[file] = standard.Sha256;
        }

        return copy;
    }

    /// <summary>
    /// True while the page must ask whether a ready schedule is to become a draft again: a ready schedule is what
    /// the church computers show, so it is not edited as it is.
    /// </summary>
    [ObservableProperty]
    public partial bool AsksToReopen { get; set; }

    /// <summary>
    /// Takes the edit lock. Says who is editing when someone else is. A schedule that is ready, also when someone
    /// made it ready after this page read it, is not taken: <see cref="AsksToReopen"/> is set instead.
    /// </summary>
    public async Task<bool> BeginEditAsync()
    {
        LockResult? result = null;
        var ready = false;
        await RunAsync(async id =>
        {
            result = await schedules.AcquireLockAsync(id, _id).ConfigureAwait(false);
            if (result.Acquired)
            {
                // Edit the latest version, which may be newer than the one on screen.
                var latest = await schedules.GetAsync(id, _id).ConfigureAwait(false);
                if (latest.Status == ScheduleStatus.Final)
                {
                    await schedules.ReleaseLockAsync(id, _id).ConfigureAwait(false);
                    Show(await schedules.GetAsync(id, _id).ConfigureAwait(false));
                    ready = true;
                    return;
                }

                Show(latest);
                await LoadLibrarySongsAsync(id).ConfigureAwait(false);
                _version = result.Version;
                _start = new UnsavedVersion(Date, Title, [.. Items]);
                LastRemoved = null;
                _savedSinceStart = false;
                SavedAt = null;
            }
        }).ConfigureAwait(false);

        if (result is { Acquired: false })
        {
            Error = PortalText.F("{0} is editing this schedule. Try again when they are done.", result.HolderName ?? "?");
        }

        AsksToReopen = ready;
        IsEditing = result?.Acquired == true && !ready;
        HasChanges = false;
        return IsEditing;
    }

    /// <summary>
    /// Renews the lock (called by a timer while editing). When the lock was lost, leaves edit mode, shows the saved
    /// schedule and keeps the user's unsaved changes in <see cref="Unsaved"/>.
    /// </summary>
    public async Task RenewAsync()
    {
        var renewed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_turn)
        {
            // A save keeps the lock alive by itself, and ends edit mode when it is the last one.
            if (!IsEditing || _writers > 0)
            {
                return;
            }

            _renewal = renewed.Task;
        }

        try
        {
            var userId = await User.IdAsync().ConfigureAwait(false);
            var result = await schedules.AcquireLockAsync(userId, _id).ConfigureAwait(false);
            if (result.Acquired && result.Version == _version + 1)
            {
                _version = result.Version;
                return;
            }

            if (result.Acquired)
            {
                // Taking the lock raises the version by one: a bigger step means the schedule was saved in between,
                // by someone whose turn came while this page slept, or by this user on another page. Saving now
                // would overwrite that work, so this page stops editing.
                await schedules.ReleaseLockAsync(userId, _id).ConfigureAwait(false);
                await StopEditingAsync(userId, PortalText.T("Someone else changed this schedule while you were away. The schedule now shows their version.")).ConfigureAwait(false);
                return;
            }

            await StopEditingAsync(userId, PortalText.F("{0} took over editing. The schedule now shows the saved version.", result.HolderName ?? "?")).ConfigureAwait(false);
        }
        catch (PortalException ex)
        {
            KeepUnsaved();
            IsEditing = false;
            HasChanges = false;
            Error = PortalText.Message(ex);
        }
        finally
        {
            renewed.SetResult();
        }
    }

    // A save and a renewal of the lock both raise the schedule's version. Running at the same moment, each would
    // take the other's step for someone else's change and end the editing; so a save waits for a renewal that is on
    // its way, and no renewal starts while a save runs.
    private readonly Lock _turn = new();
    private Task _renewal = Task.CompletedTask;
    private int _writers;

    private async Task<T> WriteAsync<T>(Func<Task<T>> write)
    {
        Task renewal;
        lock (_turn)
        {
            _writers++;
            renewal = _renewal;
        }

        try
        {
            await renewal.ConfigureAwait(false);
            return await write().ConfigureAwait(false);
        }
        finally
        {
            lock (_turn)
            {
                _writers--;
            }
        }
    }

    private async Task WriteAsync(Func<Task> write) => await WriteAsync(async () =>
    {
        await write().ConfigureAwait(false);
        return true;
    }).ConfigureAwait(false);

    /// <summary>The changes the user had not saved when the lock was lost; null when there were none.</summary>
    [ObservableProperty]
    public partial UnsavedVersion? Unsaved { get; set; }

    /// <summary>
    /// Takes the lock again and puts the kept unsaved changes back, so the user can save them over the version on
    /// screen. Items whose uploaded file is gone (removed by the other person's save) are left out, and said so.
    /// </summary>
    public async Task RestoreUnsavedAsync()
    {
        if (Unsaved is not { } kept || !await BeginEditAsync().ConfigureAwait(false))
        {
            return;
        }

        var files = (Schedule?.Files ?? []).Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
        var usable = kept.Items.Where(i => i.Files.All(files.Contains)).ToList();
        Items.Clear();
        foreach (var item in usable)
        {
            Items.Add(item);
        }

        (Date, Title) = (kept.Date, kept.Title);
        Unsaved = null;
        Changed();
        if (usable.Count < kept.Items.Count)
        {
            Error = PortalText.F("{0} items were left out because their file was removed in the meantime.", kept.Items.Count - usable.Count);
        }
    }

    /// <summary>Forgets the kept unsaved changes.</summary>
    public void DiscardUnsaved() => Unsaved = null;

    private void KeepUnsaved()
    {
        if (HasChanges)
        {
            Unsaved = new UnsavedVersion(Date, Title, [.. Items]);
        }
    }

    private async Task StopEditingAsync(Guid userId, string message)
    {
        KeepUnsaved();
        IsEditing = false;
        HasChanges = false;
        Error = message;
        try
        {
            Show(await schedules.GetAsync(userId, _id).ConfigureAwait(false));
        }
        catch (PortalException ex)
        {
            Error = PortalText.Message(ex);
        }
    }

    /// <summary>
    /// Saves the changes made so far and keeps editing (called by the page a moment after each change). Files that
    /// no item uses any more are kept until <see cref="SaveAsync"/>. When the lock was lost or someone else saved,
    /// stops editing like <see cref="RenewAsync"/>; any other refusal is shown and the changes stay unsaved.
    /// </summary>
    public Task<bool> AutosaveAsync() => WriteAsync(AutosaveNowAsync);

    private async Task<bool> AutosaveNowAsync()
    {
        if (!IsEditing || !HasChanges || IsBusy || IsSaving)
        {
            return false;
        }

        var changes = _changeCount;
        IsSaving = true;
        Guid userId = default;
        try
        {
            userId = await User.IdAsync().ConfigureAwait(false);
            _version = await schedules.SaveKeepingFilesAsync(userId, _id, _version, Date, Title, ScheduleState, [.. Items]).ConfigureAwait(false);
            _savedSinceStart = true;
            HasChanges = _changeCount != changes;
            SavedAt = DateTimeOffset.Now;
            return true;
        }
        catch (PortalException ex) when (ex.Kind == PortalErrorKind.Conflict)
        {
            await StopEditingAsync(userId, PortalText.Message(ex)).ConfigureAwait(false);
            return false;
        }
        catch (PortalException ex)
        {
            Error = PortalText.Message(ex);
            return false;
        }
        finally
        {
            IsSaving = false;
        }
    }

    /// <summary>Saves the last changes, gives up the lock and leaves edit mode.</summary>
    public Task SaveAsync() => WriteAsync(SaveNowAsync);

    private async Task SaveNowAsync()
    {
        if (!IsEditing)
        {
            return;
        }

        if (!HasChanges && !_savedSinceStart)
        {
            await CancelNowAsync().ConfigureAwait(false); // Nothing to save: only give the lock back.
            return;
        }

        if (await RunAsync(async id =>
            {
                _version = await schedules.SaveAsync(id, _id, _version, Date, Title, ScheduleState, [.. Items]).ConfigureAwait(false);
                await schedules.ReleaseLockAsync(id, _id).ConfigureAwait(false);
                Show(await schedules.GetAsync(id, _id).ConfigureAwait(false));
            }, "The schedule was saved.").ConfigureAwait(false))
        {
            IsEditing = false;
            HasChanges = false;
        }
    }

    /// <summary>
    /// Puts the schedule back as it was when editing started (saving that over the changes that were saved in the
    /// meantime), gives up the lock and leaves edit mode.
    /// </summary>
    public Task UndoChangesAsync() => WriteAsync(UndoChangesNowAsync);

    private async Task UndoChangesNowAsync()
    {
        if (!IsEditing)
        {
            return;
        }

        if (!_savedSinceStart || _start is not { } start)
        {
            await CancelNowAsync().ConfigureAwait(false);
            return;
        }

        if (await RunAsync(async id =>
            {
                _version = await schedules.SaveAsync(id, _id, _version, start.Date, start.Title, ScheduleState, start.Items).ConfigureAwait(false);
                await schedules.ReleaseLockAsync(id, _id).ConfigureAwait(false);
                Show(await schedules.GetAsync(id, _id).ConfigureAwait(false));
            }, "Your changes were undone.").ConfigureAwait(false))
        {
            IsEditing = false;
            HasChanges = false;
        }
    }

    /// <summary>Leaves edit mode without saving the changes made since the last save.</summary>
    public Task CancelAsync() => WriteAsync(CancelNowAsync);

    private async Task CancelNowAsync()
    {
        if (!IsEditing)
        {
            return;
        }

        await RunAsync(async id =>
        {
            await schedules.ReleaseLockAsync(id, _id).ConfigureAwait(false);
            Show(await schedules.GetAsync(id, _id).ConfigureAwait(false));
        }).ConfigureAwait(false);
        IsEditing = false;
        HasChanges = false;
    }

    /// <summary>Saves the changes not saved yet and gives up the lock when the page closes; never throws.</summary>
    public async Task LeaveAsync()
    {
        if (!IsEditing)
        {
            return;
        }

        try
        {
            await AutosaveAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException)
        {
            // The changes made in the last moment are lost; the earlier ones were saved.
        }

        if (!IsEditing)
        {
            return; // The save found the lock lost; nothing to give up.
        }

        IsEditing = false;
        try
        {
            await schedules.ReleaseLockAsync(await User.IdAsync().ConfigureAwait(false), _id).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is PortalException or UnauthorizedAccessException or InvalidOperationException)
        {
            // The lock runs out by itself.
        }
    }

    /// <summary>Marks the schedule final (apps may then download it) or back to draft, without edit mode.</summary>
    /// <summary>Who does what in this service.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<RoleView> Roles { get; set; } = [];

    /// <summary>The members a task can be given to.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<(Guid Id, string Name)> People { get; set; } = [];

    /// <summary>Adds a task, done by a member or by someone without an account. True when added.</summary>
    public Task<bool> AddRoleAsync(string? role, Guid? memberId, string? personName) => RunAsync(async id =>
    {
        await roles.AddAsync(id, _id, role ?? string.Empty, memberId, personName).ConfigureAwait(false);
        Roles = await roles.ListAsync(id, _id).ConfigureAwait(false);
    });

    /// <summary>The proposed roster: who could do the tasks this service lacks; null until one was asked for.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<RosterProposal>? Roster { get; set; }

    /// <summary>Proposes who does the tasks this service does not have yet. Nothing is added by it.</summary>
    public Task<bool> ProposeRosterAsync() => RunAsync(async id => Roster = await roles.ProposeAsync(id, _id).ConfigureAwait(false));

    /// <summary>Puts the proposal away.</summary>
    public void CloseRoster() => Roster = null;

    /// <summary>Adds one proposed task, or with null every proposed task that has someone.</summary>
    public Task<bool> AcceptRosterAsync(RosterProposal? one) => RunAsync(async id =>
    {
        foreach (var proposal in (Roster ?? []).Where(p => p.UserId is not null && (one is null || ReferenceEquals(p, one))).ToList())
        {
            await roles.AddAsync(id, _id, proposal.Role, proposal.UserId, null).ConfigureAwait(false);
            Roster = [.. Roster!.Where(p => !ReferenceEquals(p, proposal))];
        }

        Roles = await roles.ListAsync(id, _id).ConfigureAwait(false);
        if (Roster is { Count: 0 })
        {
            Roster = null;
        }
    });

    /// <summary>Removes a task.</summary>
    public Task<bool> RemoveRoleAsync(Guid roleId) => RunAsync(async id =>
    {
        await roles.RemoveAsync(id, roleId).ConfigureAwait(false);
        Roles = await roles.ListAsync(id, _id).ConfigureAwait(false);
    });

    /// <summary>The path of the schedule's read-only share link (after the portal address), or null when not shared.</summary>
    [ObservableProperty]
    public partial string? ShareLink { get; set; }

    /// <summary>Shares the schedule, or gives it a new link: the old one stops working.</summary>
    public Task ShareAsync() => RunAsync(async id => ShareLink = await sharing.ShareAsync(id, _id).ConfigureAwait(false));

    /// <summary>Stops sharing: the link stops working at once.</summary>
    public Task StopSharingAsync() => RunAsync(async id =>
    {
        await sharing.StopSharingAsync(id, _id).ConfigureAwait(false);
        ShareLink = null;
    }, "The schedule is no longer shared. The link no longer works.");

    /// <summary>The notes on this schedule, for everyone who plans it, oldest first.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<CommentView> Comments { get; set; } = [];

    /// <summary>Writes a note on the schedule; <paramref name="link"/> opens it from the e-mail. True when written.</summary>
    public Task<bool> CommentAsync(string? text, Uri? link) => RunAsync(async id =>
    {
        await notes.CommentAsync(id, _id, text ?? string.Empty, link: link).ConfigureAwait(false);
        Comments = await notes.ListCommentsAsync(id, _id).ConfigureAwait(false);
    });

    /// <summary>Deletes a note on the schedule (the writer's own, or any for owners).</summary>
    public Task<bool> DeleteCommentAsync(Guid commentId) => RunAsync(async id =>
    {
        await notes.DeleteCommentAsync(id, commentId).ConfigureAwait(false);
        Comments = await notes.ListCommentsAsync(id, _id).ConfigureAwait(false);
    });

    /// <summary>Saves the schedule's items, without media, as a template to start later schedules from.</summary>
    public async Task<bool> SaveAsTemplateAsync(string? name)
    {
        var ok = await RunAsync(id => schedules.SaveTemplateAsync(id, _id, name ?? string.Empty)).ConfigureAwait(false);
        if (ok)
        {
            Status = PortalText.F("The template {0} was saved. Choose it under Start with when you create a schedule.", name!.Trim());
        }

        return ok;
    }

    public Task SetStatusAsync(ScheduleStatus status) => RunAsync(async id =>
    {
        AsksToReopen = false;
        await schedules.SetStatusAsync(id, _id, status).ConfigureAwait(false);
        Show(await schedules.GetAsync(id, _id).ConfigureAwait(false));
    }, status == ScheduleStatus.Final ? "The schedule is ready: the church computers can pick it up." : "The schedule is a draft again.");

    public void Move(int index, int offset)
    {
        var target = index + offset;
        if (!IsEditing || index < 0 || index >= Items.Count || target < 0 || target >= Items.Count)
        {
            return;
        }

        Items.Move(index, target);
        Changed();
    }

    public void Remove(int index)
    {
        if (IsEditing && index >= 0 && index < Items.Count)
        {
            if (ReferenceEquals(Items[index], InsertAfter))
            {
                InsertAfter = index > 0 ? Items[index - 1] : null;
            }

            LastRemoved = (Items[index], index);
            Items.RemoveAt(index);
            Changed();
        }
    }

    /// <summary>The item removed last and its place, until it is put back or editing ends; for an Undo button.</summary>
    [ObservableProperty]
    public partial (ScheduleItem Item, int Index)? LastRemoved { get; set; }

    /// <summary>Puts the item removed last back in its place (or at the end when the list got shorter).</summary>
    public bool UndoRemove()
    {
        if (!IsEditing || LastRemoved is not { } removed || Items.Count >= ScheduleService.MaxItems)
        {
            return false;
        }

        Items.Insert(Math.Min(removed.Index, Items.Count), removed.Item);
        LastRemoved = null;
        Changed();
        return true;
    }

    /// <summary>
    /// The item that new items go after; null adds them at the end. After an item is added there, the new item takes
    /// its place, so several items added one after the other stay in that order.
    /// </summary>
    [ObservableProperty]
    public partial ScheduleItem? InsertAfter { get; set; }

    /// <summary>True to add the next item at the start; it then becomes <see cref="InsertAfter"/>.</summary>
    [ObservableProperty]
    public partial bool InsertAtStart { get; set; }

    /// <summary>The item added last, for the page to name it.</summary>
    public ScheduleItem? LastAdded { get; private set; }

    /// <summary>Changes the title and text of an announcement in the schedule.</summary>
    public bool UpdateText(ScheduleItem item, string? title, string? text)
    {
        if (!IsEditing || item is not TextItem old || Items.IndexOf(item) is var index && index < 0)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(title))
        {
            Error = PortalText.T("Enter a title.");
            return false;
        }

        Replace(index, new TextItem(title.Trim(), text ?? string.Empty) { BackgroundPath = old.BackgroundPath, BackgroundName = old.BackgroundName, AdvanceSeconds = old.AdvanceSeconds, Loop = old.Loop, Heading = old.Heading, Link = old.Link });
        return true;
    }

    /// <summary>
    /// Chooses the verses of a song to sing in this service ("1, 3, 5"; empty sings the whole song) and changes its
    /// lyrics. The song in the library keeps all its verses, and its lyrics too unless <paramref name="inLibrary"/>
    /// is true: then the new lyrics are saved there straight away, while its other details stay as they are.
    /// </summary>
    public async Task<bool> UpdateSongAsync(ScheduleItem item, string? verses, string? lyrics, bool inLibrary)
    {
        if (!IsEditing || item is not SongItem old || Items.IndexOf(item) < 0)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(verses) && VerseSelection.Parse(verses) is null)
        {
            Error = PortalText.T("Write the verses as numbers, such as 1, 3, 5 or 1-3.");
            return false;
        }

        var song = old.Song.Clone();
        song.Lyrics = lyrics ?? string.Empty;
        if (inLibrary && !await SaveLyricsAsync(song).ConfigureAwait(false))
        {
            return false;
        }

        if (Items.IndexOf(item) is var index && index < 0)
        {
            return false; // Taken out of the schedule while the library was saved.
        }

        Replace(index, new SongItem(song) { Translation = old.Translation, Verses = verses, SheetMusic = old.SheetMusic, ShowSheetMusic = old.ShowSheetMusic });
        return true;
    }

    // Saves the lyrics of a schedule's song in the library, unless someone changed them there since this page read them.
    private async Task<bool> SaveLyricsAsync(Song song)
    {
        var changed = false;
        var ok = await RunAsync(async id =>
        {
            var library = await songs.GetAsync(id, song.SyncId).ConfigureAwait(false);
            changed = _librarySongs.TryGetValue(song.SyncId, out var known) && known.Lyrics != library.Lyrics;
            if (!changed && library.Lyrics != song.Lyrics)
            {
                library.Lyrics = song.Lyrics;
                await songs.SaveAsync(id, library).ConfigureAwait(false);
            }

            _librarySongs[song.SyncId] = library;
        }).ConfigureAwait(false);
        if (changed)
        {
            Error = PortalText.T("Someone changed these lyrics in the song library in the meantime. Check them there, or choose Apply again to replace them with yours.");
        }

        return ok && !changed;
    }

    /// <summary>Changes the title and the minutes of a countdown in the schedule.</summary>
    public bool UpdateCountdown(ScheduleItem item, string? title, int minutes)
    {
        if (!IsEditing || item is not CountdownItem old || Items.IndexOf(item) is var index && index < 0)
        {
            return false;
        }

        if (minutes is < 1 or > 600)
        {
            Error = PortalText.F("Choose between {0} and {1} minutes.", 1, 600);
            return false;
        }

        Replace(index, new CountdownItem(string.IsNullOrWhiteSpace(title) ? PortalText.T("Countdown") : title.Trim(),
            old.Spec with { Duration = TimeSpan.FromMinutes(minutes), Until = null }));
        return true;
    }

    /// <summary>
    /// Changes the reference of a Bible passage in the schedule, reading it from the library Bible
    /// <paramref name="bibleName"/> (the only one when empty).
    /// </summary>
    public async Task<bool> UpdatePassageAsync(ScheduleItem item, string? bibleName, string? reference)
    {
        if (!IsEditing || item is not BiblePassageItem || Items.IndexOf(item) < 0)
        {
            return false;
        }

        var passage = await PassageAsync(bibleName, reference).ConfigureAwait(false);
        if (passage is null || Items.IndexOf(item) is var index && index < 0)
        {
            return false;
        }

        Replace(index, passage);
        return true;
    }

    private void Replace(int index, ScheduleItem item)
    {
        item.ThemeName = Items[index].ThemeName;
        item.Actions = Items[index].Actions;
        item.ContinueWhenDone = Items[index].ContinueWhenDone;
        if (ReferenceEquals(Items[index], InsertAfter))
        {
            InsertAfter = item;
        }

        Items[index] = item;
        Error = null;
        Changed();
    }

    public void AddText(string title, string text)
    {
        if (!IsEditing || string.IsNullOrWhiteSpace(title))
        {
            Error = PortalText.T("Enter a title.");
            return;
        }

        Add(new TextItem(title.Trim(), text ?? string.Empty));
    }

    /// <summary>Adds a countdown of <paramref name="minutes"/> minutes.</summary>
    public void AddCountdown(string title, int minutes)
    {
        if (!IsEditing || minutes is < 1 or > 600)
        {
            Error = PortalText.F("Choose between {0} and {1} minutes.", 1, 600);
            return;
        }

        Add(new CountdownItem(string.IsNullOrWhiteSpace(title) ? PortalText.T("Countdown") : title.Trim(), new CountdownSpec { Duration = TimeSpan.FromMinutes(minutes) }));
    }

    /// <summary>Adds the order of service: a slide with the titles of the other items, kept up to date.</summary>
    public void AddOverview()
    {
        if (IsEditing)
        {
            Add(new OverviewItem(PortalText.T("Order of service")));
        }
    }

    public Task SearchSongsAsync(string? query) => RunAsync(async id =>
    {
        SongResults = await songs.SearchAsync(id, query).ConfigureAwait(false);
        SearchedQuery = query?.Trim() ?? string.Empty;
        PreviewSongId = null;
        PreviewSong = null;
    });

    /// <summary>
    /// Asks the organisation's AI service which songs of the library fit a theme; <paramref name="extra"/> holds more
    /// wishes. The answer can take a while, so the editor is not held busy meanwhile: it keeps saving and renewing its lock.
    /// </summary>
    public async Task<bool> SuggestSongsAsync(string? theme, string? extra)
    {
        if (IsSuggesting)
        {
            return false;
        }

        IsSuggesting = true;
        SuggestionError = null;
        SongSuggestions = null;
        try
        {
            SongSuggestions = await songs.SuggestAsync(await User.IdAsync().ConfigureAwait(false), theme, extra).ConfigureAwait(false);
            return true;
        }
        catch (PortalException ex)
        {
            SuggestionError = PortalText.Message(ex);
            return false;
        }
        finally
        {
            IsSuggesting = false;
        }
    }

    /// <summary>Forgets the last search, as when the search field is emptied.</summary>
    public void ClearSearch()
    {
        SongResults = [];
        SearchedQuery = null;
        PreviewSongId = null;
        PreviewSong = null;
    }

    /// <summary>Lists the Bible files in the library, for the passage form.</summary>
    public Task LoadBiblesAsync() => RunAsync(async id =>
        Bibles = [.. (await library.ListFilesAsync(id, LibraryFileKind.Bible).ConfigureAwait(false))
            .Select(f => f.Name).Order(StringComparer.OrdinalIgnoreCase)]);

    /// <summary>
    /// Adds a Bible passage, such as "John 3:16-18", from a Bible in the library (the only one when
    /// <paramref name="bibleName"/> is empty). Returns false, with <see cref="ViewModelBase.Error"/> set, when the
    /// reference cannot be read or is not in that Bible.
    /// </summary>
    public async Task<bool> AddPassageAsync(string? bibleName, string? reference)
    {
        if (!IsEditing || await PassageAsync(bibleName, reference).ConfigureAwait(false) is not { } item)
        {
            return false;
        }

        var count = Items.Count;
        Add(item);
        return Items.Count > count;
    }

    // Reads a passage from a Bible in the library (the only one when bibleName is empty); null, with Error set,
    // when the reference cannot be read or is not in that Bible.
    private async Task<BiblePassageItem?> PassageAsync(string? bibleName, string? reference)
    {
        if (!BibleReferenceParser.TryParse(reference, out var parsed))
        {
            Error = PortalText.T("Enter a reference such as John 3:16-18 or Psalm 23.");
            return null;
        }

        var name = string.IsNullOrWhiteSpace(bibleName) ? (Bibles.Count == 1 ? Bibles[0] : null) : bibleName.Trim();
        if (name is null)
        {
            Error = PortalText.T(Bibles.Count == 0 ? "The library has no Bibles yet. Add one on the Bibles & media page." : "Choose a Bible.");
            return null;
        }

        BiblePassageItem? item = null;
        var loaded = await RunAsync(async id =>
        {
            if (!_bibles.TryGetValue(name, out var bible))
            {
                bible = await library.LoadBibleAsync(id, name).ConfigureAwait(false);
                _bibles[name] = bible;
            }

            item = BiblePassageItem.Create(bible, parsed);
        }).ConfigureAwait(false);
        if (!loaded)
        {
            return null;
        }

        if (item is null)
        {
            Error = PortalText.F("{0} was not found in this Bible.", reference!.Trim());
        }

        return item;
    }

    /// <summary>Shows the lyrics of a found song, or hides them when that song is already shown.</summary>
    public Task TogglePreviewAsync(Guid songId)
    {
        if (PreviewSongId == songId)
        {
            PreviewSongId = null;
            PreviewSong = null;
            return Task.CompletedTask;
        }

        return RunAsync(async id =>
        {
            var song = await songs.GetAsync(id, songId).ConfigureAwait(false);
            PreviewSongId = songId;
            PreviewSong = song;
        });
    }

    /// <summary>Adds a library song (a snapshot, like the desktop app does).</summary>
    public Task AddSongAsync(Guid songId) => IsEditing
        ? RunAsync(async id => await AddFromLibraryAsync(id, songId).ConfigureAwait(false))
        : Task.CompletedTask;

    private async Task AddFromLibraryAsync(Guid userId, Guid songId)
    {
        var song = await songs.GetAsync(userId, songId).ConfigureAwait(false);
        _librarySongs[songId] = song;
        Add(new SongItem(song));
    }

    /// <summary>
    /// Library songs that look like the new song the page tried to add; set by <see cref="AddNewSongAsync"/>, which
    /// then adds nothing until it is told to go ahead anyway.
    /// </summary>
    [ObservableProperty]
    public partial IReadOnlyList<SongListItem> SimilarSongs { get; set; } = [];

    /// <summary>
    /// Adds a song that is not in the library yet: saves it in the song library straight away (linked apps get it
    /// at their next sync, even when the schedule is not saved) and adds it to the schedule. When songs in the library
    /// look the same, it first only fills <see cref="SimilarSongs"/>, unless <paramref name="anyway"/> is true.
    /// Returns true when the song was saved and added, so the page can clear its form.
    /// </summary>
    public async Task<bool> AddNewSongAsync(string? title, string? author, string? lyrics, bool anyway = false)
    {
        if (!IsEditing)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(title))
        {
            Error = PortalText.T("Enter the title of the song.");
            return false;
        }

        if (Items.Count >= ScheduleService.MaxItems)
        {
            Error = PortalText.F("A schedule holds at most {0} items.", ScheduleService.MaxItems);
            return false;
        }

        var added = false;
        await RunAsync(async id =>
        {
            SimilarSongs = anyway ? [] : await songs.SimilarAsync(id, title, lyrics).ConfigureAwait(false);
            if (SimilarSongs.Count > 0)
            {
                return;
            }

            var song = new Song { Title = title.Trim(), Author = author?.Trim() ?? string.Empty, Lyrics = lyrics ?? string.Empty };
            var songId = await songs.SaveAsync(id, song).ConfigureAwait(false);
            await AddFromLibraryAsync(id, songId).ConfigureAwait(false);
            added = true;
        }).ConfigureAwait(false);
        return added;
    }

    /// <summary>
    /// Adds a picture, video, music, PDF or PowerPoint file that the page uploaded (see <c>Api/Uploads.cs</c>), from
    /// the upload's answer: the stored file's address and its name.
    /// </summary>
    public void AddUploaded(string? answer)
    {
        if (!IsEditing)
        {
            return;
        }

        try
        {
            var uploaded = string.IsNullOrWhiteSpace(answer) ? null : System.Text.Json.JsonSerializer.Deserialize<Api.UploadedItem>(answer, System.Text.Json.JsonSerializerOptions.Web);
            if (uploaded is null || string.IsNullOrEmpty(uploaded.Path))
            {
                Error = PortalText.T("Something went wrong.");
                return;
            }

            Add(ScheduleService.UploadedItem(uploaded.Path, uploaded.Name));
        }
        catch (System.Text.Json.JsonException)
        {
            Error = PortalText.T("Something went wrong.");
        }
        catch (PortalException ex)
        {
            Error = PortalText.Message(ex);
        }
    }

    /// <summary>The file extensions of these kinds of items, for the browser's file window.</summary>
    public static string Accept(params ScheduleItemKind[] kinds) => string.Join(',', kinds.SelectMany(k => ScheduleItemTypes.Of(k).Extensions));

    /// <summary>The name of an item kind in the user's language.</summary>
    public static string KindName(ScheduleItem item) => ScheduleItemTypes.Of((item ?? throw new ArgumentNullException(nameof(item))).Kind).DisplayName();

    /// <summary>A symbol for an item kind (hidden from screen readers; the kind name is read instead).</summary>
    public static string Glyph(ScheduleItem item) => ScheduleItemTypes.Of((item ?? throw new ArgumentNullException(nameof(item))).Kind).Glyph;

    private void Add(ScheduleItem item)
    {
        if (Items.Count >= ScheduleService.MaxItems)
        {
            Error = PortalText.F("A schedule holds at most {0} items.", ScheduleService.MaxItems);
            return;
        }

        var (position, follow) = (Items.Count, false);
        if (InsertAtStart)
        {
            (position, follow) = (0, true);
        }
        else if (InsertAfter is { } after && Items.IndexOf(after) is var index && index >= 0)
        {
            (position, follow) = (index + 1, true);
        }

        Items.Insert(position, item);
        InsertAtStart = false;
        InsertAfter = follow ? item : null;

        LastAdded = item;
        Error = null; // An earlier mistake no longer applies once something was added.
        Changed();
    }

    /// <summary>Notes a change made on the page itself, such as the title or the date.</summary>
    public void MarkChanged() => Changed();

    private void Changed()
    {
        _changeCount++;
        HasChanges = true;
        Status = null;
        OnPropertyChanged(nameof(Items));
    }

    private void Show(ScheduleDetail detail)
    {
        Schedule = detail;
        _version = detail.Version;
        Date = detail.Date;
        Title = detail.Title;
        ScheduleState = detail.Status;
        InsertAfter = null;
        InsertAtStart = false;
        _fileHashes.Clear();
        foreach (var file in detail.Files)
        {
            _fileHashes[file.Id] = file.Sha256;
        }

        Items.Clear();
        foreach (var item in detail.Items)
        {
            Items.Add(item);
        }
    }
}

/// <summary>Changes the user made but could not save, kept when the edit lock was lost.</summary>
public sealed record UnsavedVersion(DateOnly Date, string Title, IReadOnlyList<ScheduleItem> Items);
