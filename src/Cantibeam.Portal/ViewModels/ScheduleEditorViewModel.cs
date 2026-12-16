using System.Collections.ObjectModel;
using Cantibeam.Core.Bible;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;
using Cantibeam.Portal.Infrastructure;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Library;
using Cantibeam.Portal.Services.Planning;
using Cantibeam.Sync.Contracts;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.Portal.ViewModels;

/// <summary>
/// One schedule: read by everyone, edited by one person at a time. Entering edit mode takes the edit lock; the
/// page renews it every <see cref="RenewInterval"/> while open, and gives it up on save, cancel or leaving.
/// </summary>
public sealed partial class ScheduleEditorViewModel(CurrentUser user, ScheduleService schedules, SongLibraryService songs, LibraryService library) : ViewModelBase(user)
{
    /// <summary>How often an open editor renews its lock (the lock itself lasts two minutes).</summary>
    public static readonly TimeSpan RenewInterval = TimeSpan.FromSeconds(30);

    private Guid _id;
    private int _version;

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
        return RunAsync(async id => Show(await schedules.GetAsync(id, scheduleId).ConfigureAwait(false)));
    }

    /// <summary>Takes the edit lock. Says who is editing when someone else is.</summary>
    public async Task<bool> BeginEditAsync()
    {
        LockResult? result = null;
        await RunAsync(async id =>
        {
            result = await schedules.AcquireLockAsync(id, _id).ConfigureAwait(false);
            if (result.Acquired)
            {
                // Edit the latest version, which may be newer than the one on screen.
                Show(await schedules.GetAsync(id, _id).ConfigureAwait(false));
                _version = result.Version;
            }
        }).ConfigureAwait(false);

        if (result is { Acquired: false })
        {
            Error = PortalText.F("{0} is editing this schedule. Try again when they are done.", result.HolderName ?? "?");
        }

        IsEditing = result?.Acquired == true;
        HasChanges = false;
        return IsEditing;
    }

    /// <summary>Renews the lock (called by a timer while editing). Leaves edit mode when the lock was lost.</summary>
    public async Task RenewAsync()
    {
        if (!IsEditing)
        {
            return;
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
                IsEditing = false;
                Error = PortalText.T("Someone else changed this schedule while you were away. The schedule now shows their version.");
                Show(await schedules.GetAsync(userId, _id).ConfigureAwait(false));
                HasChanges = false;
                return;
            }

            IsEditing = false;
            Error = PortalText.F("{0} took over editing; your unsaved changes could not be kept.", result.HolderName ?? "?");
        }
        catch (PortalException ex)
        {
            IsEditing = false;
            Error = PortalText.Message(ex);
        }
    }

    public async Task SaveAsync()
    {
        if (!IsEditing)
        {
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

    /// <summary>Leaves edit mode without saving.</summary>
    public async Task CancelAsync()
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

    /// <summary>Gives up the lock when the page closes; never throws.</summary>
    public async Task LeaveAsync()
    {
        if (!IsEditing)
        {
            return;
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
    public Task SetStatusAsync(ScheduleStatus status) => RunAsync(async id =>
    {
        await schedules.SetStatusAsync(id, _id, status).ConfigureAwait(false);
        Show(await schedules.GetAsync(id, _id).ConfigureAwait(false));
    }, status == ScheduleStatus.Final ? "The schedule is final: linked apps can download it." : "The schedule is a draft again.");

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
            Items.RemoveAt(index);
            Changed();
        }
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

    public Task SearchSongsAsync(string? query) => RunAsync(async id =>
    {
        SongResults = await songs.SearchAsync(id, query).ConfigureAwait(false);
        SearchedQuery = query?.Trim() ?? string.Empty;
        PreviewSongId = null;
        PreviewSong = null;
    });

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
        if (!IsEditing)
        {
            return false;
        }

        if (!BibleReferenceParser.TryParse(reference, out var parsed))
        {
            Error = PortalText.T("Enter a reference such as John 3:16-18 or Psalm 23.");
            return false;
        }

        var name = string.IsNullOrWhiteSpace(bibleName) ? (Bibles.Count == 1 ? Bibles[0] : null) : bibleName.Trim();
        if (name is null)
        {
            Error = PortalText.T(Bibles.Count == 0 ? "The library has no Bibles yet. Add one on the Library page." : "Choose a Bible.");
            return false;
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
            return false;
        }

        if (item is null)
        {
            Error = PortalText.F("{0} was not found in this Bible.", reference!.Trim());
            return false;
        }

        var count = Items.Count;
        Add(item);
        return Items.Count > count;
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
        ? RunAsync(async id => Add(new SongItem(await songs.GetAsync(id, songId).ConfigureAwait(false))))
        : Task.CompletedTask;

    /// <summary>
    /// Adds a song that is not in the library yet: saves it in the song library straight away (linked apps get it
    /// at their next sync, even when the schedule is not saved) and adds it to the schedule. Returns true when
    /// both happened, so the page can clear its form.
    /// </summary>
    public async Task<bool> AddNewSongAsync(string? title, string? author, string? lyrics)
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
            var song = new Song { Title = title.Trim(), Author = author?.Trim() ?? string.Empty, Lyrics = lyrics ?? string.Empty };
            var songId = await songs.SaveAsync(id, song).ConfigureAwait(false);
            Add(new SongItem(await songs.GetAsync(id, songId).ConfigureAwait(false)));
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

        Items.Add(item);
        Error = null; // An earlier mistake no longer applies once something was added.
        Changed();
    }

    private void Changed()
    {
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
        Items.Clear();
        foreach (var item in detail.Items)
        {
            Items.Add(item);
        }
    }
}
