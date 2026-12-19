using System.Collections.ObjectModel;
using Cantibeam.App.Services;
using Cantibeam.Core.Settings;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cantibeam.App.ViewModels;

/// <summary>One music file of a list, as the music panel shows it.</summary>
public sealed partial class MusicTrack(string path) : ObservableObject
{
    public string Path { get; } = path;

    public string Name { get; } = System.IO.Path.GetFileNameWithoutExtension(path);

    [ObservableProperty]
    public partial bool IsCurrent { get; set; }
}

/// <summary>
/// Music that plays on while the slides change, from lists kept on this computer. It starts again after the last
/// file, and waits while a video or sound of the schedule is live.
/// </summary>
public sealed partial class MusicPlayer : ViewModelBase, IDisposable
{
    private readonly AppSettings _settings;
    private readonly Func<Task> _save;
    private readonly Func<int, int> _random;
    private bool _isWaiting;
    private bool _startsAfterWait;

    /// <param name="settings">Where the lists are kept.</param>
    /// <param name="save">Saves the settings after a change.</param>
    /// <param name="random">A number from 0 up to its argument, for shuffling; tests pass their own.</param>
    public MusicPlayer(AppSettings settings, Func<Task> save, Func<int, int>? random = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        _save = save;
        _random = random ?? Random.Shared.Next;
        Lists = [.. settings.MusicLists.Select(l => l.Name)];
        Playback.Volume = Math.Clamp(settings.MusicVolume, 0, 100);
        Playback.Ended += (_, _) => Move(1);
        Playback.Restarted += (_, _) => Problem?.Invoke(Loc.T("The video player stopped responding and was started again."));
        Playback.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MediaPlayback.Volume))
            {
                _settings.MusicVolume = (int)Math.Clamp(Playback.Volume, 0, 100);
            }
        };
        SelectedList = Lists.FirstOrDefault();
    }

    public MediaPlayback Playback { get; } = new() { AudioOnly = true };

    /// <summary>Something that cannot play, said in words for the status line.</summary>
    public event Action<string>? Problem;

    public ObservableCollection<string> Lists { get; }

    public ObservableCollection<MusicTrack> Tracks { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteListCommand))]
    public partial string? SelectedList { get; set; }

    /// <summary>The name for a new list.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddListCommand))]
    public partial string NewListName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsShuffled { get; set; }

    /// <summary>The list that is playing; null when the music is off.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOn))]
    [NotifyPropertyChangedFor(nameof(Status))]
    public partial string? PlayingList { get; private set; }

    /// <summary>The file that is playing; null when the music is off.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status))]
    public partial string? CurrentFile { get; private set; }

    public bool IsOn => PlayingList is not null;

    public string Status => PlayingList is null || CurrentFile is null
        ? Loc.T("The music is off.")
        : $"{PlayingList}: {Path.GetFileNameWithoutExtension(CurrentFile)}";

    private MusicList? Find(string? name) =>
        _settings.MusicLists.FirstOrDefault(l => string.Equals(l.Name, name?.Trim(), StringComparison.OrdinalIgnoreCase));

    partial void OnSelectedListChanged(string? value)
    {
        Tracks.Clear();
        foreach (var file in Find(value)?.Files ?? [])
        {
            Tracks.Add(new MusicTrack(file));
        }

        MarkCurrent();
    }

    private void MarkCurrent()
    {
        var isShown = IsOn && string.Equals(PlayingList, SelectedList, StringComparison.OrdinalIgnoreCase);
        foreach (var track in Tracks)
        {
            track.IsCurrent = isShown && string.Equals(track.Path, CurrentFile, StringComparison.Ordinal);
        }
    }

    // ---- Playing ----

    /// <summary>Starts a list by name, or the chosen one; false when there is none of that name or it is empty.</summary>
    public bool Play(string? name = null)
    {
        var list = Find(string.IsNullOrWhiteSpace(name) ? SelectedList : name);
        if (list is null || list.Files.Count == 0)
        {
            Problem?.Invoke(list is null && !string.IsNullOrWhiteSpace(name)
                ? Loc.F("There is no music list “{0}” on this computer.", name)
                : Loc.T("There is no music in the list yet."));
            return false;
        }

        PlayingList = list.Name;
        SelectedList = list.Name;
        CurrentFile = null;
        return PlayFrom(list, IsShuffled ? _random(list.Files.Count) : 0, 1);
    }

    /// <summary>Plays one file of the chosen list, and goes on from there.</summary>
    public void PlayTrack(MusicTrack track)
    {
        ArgumentNullException.ThrowIfNull(track);
        if (Find(SelectedList) is { } list && list.Files.IndexOf(track.Path) is var index and >= 0)
        {
            PlayingList = list.Name;
            PlayFrom(list, index, 1);
        }
    }

    // A file that is gone is passed over; when none of them can play, the music stops and says why.
    private bool PlayFrom(MusicList list, int index, int step)
    {
        var count = list.Files.Count;
        for (var tried = 0; tried < count; tried++)
        {
            var file = list.Files[((index + tried * step) % count + count) % count];
            if (_isWaiting)
            {
                Playback.Stop();
                _startsAfterWait = true;
                CurrentFile = file;
                MarkCurrent();
                return true;
            }

            Playback.Stop(); // The same file again has to start over.
            Playback.Play(file);
            if (Playback.UnavailableReason is null)
            {
                CurrentFile = file;
                MarkCurrent();
                return true;
            }
        }

        var reason = Playback.UnavailableReason;
        Stop();
        if (reason is not null)
        {
            Problem?.Invoke(reason);
        }

        return false;
    }

    private void Move(int step)
    {
        if (Find(PlayingList) is not { Files.Count: > 0 } list)
        {
            Stop();
            return;
        }

        var at = CurrentFile is null ? -1 : list.Files.IndexOf(CurrentFile);
        // Shuffled: any other file than this one.
        var next = IsShuffled && list.Files.Count > 1 ? at + 1 + _random(list.Files.Count - 1) : at + step;
        PlayFrom(list, next, step);
    }

    /// <summary>Holds the music while a video or sound of the schedule is live, and lets it go on after.</summary>
    public void Wait(bool isWaiting)
    {
        if (_isWaiting == isWaiting)
        {
            return;
        }

        _isWaiting = isWaiting;
        if (!IsOn)
        {
            return;
        }

        if (!isWaiting && _startsAfterWait && Find(PlayingList) is { } list && CurrentFile is not null)
        {
            _startsAfterWait = false;
            PlayFrom(list, list.Files.IndexOf(CurrentFile), 1);
        }
        else
        {
            Playback.SetPaused(isWaiting);
        }
    }

    [RelayCommand]
    private void Toggle()
    {
        if (IsOn)
        {
            Stop();
        }
        else
        {
            Play();
        }
    }

    [RelayCommand]
    private void Next()
    {
        if (IsOn)
        {
            Move(1);
        }
    }

    [RelayCommand]
    private void Previous()
    {
        if (IsOn)
        {
            Move(-1);
        }
    }

    /// <summary>Stops the music; it fades out as set in Options.</summary>
    public void Stop()
    {
        PlayingList = null;
        CurrentFile = null;
        _startsAfterWait = false;
        Playback.Stop();
        MarkCurrent();
    }

    // ---- Lists ----

    private bool CanAddList() => !string.IsNullOrWhiteSpace(NewListName) && Find(NewListName) is null;

    [RelayCommand(CanExecute = nameof(CanAddList))]
    private async Task AddListAsync()
    {
        var name = NewListName.Trim();
        _settings.MusicLists.Add(new MusicList { Name = name });
        Lists.Add(name);
        SelectedList = name;
        NewListName = string.Empty;
        await _save();
    }

    private bool CanDeleteList() => Find(SelectedList) is not null;

    [RelayCommand(CanExecute = nameof(CanDeleteList))]
    private async Task DeleteListAsync()
    {
        if (Find(SelectedList) is not { } list)
        {
            return;
        }

        if (string.Equals(PlayingList, list.Name, StringComparison.Ordinal))
        {
            Stop();
        }

        _settings.MusicLists.Remove(list);
        Lists.Remove(list.Name);
        SelectedList = Lists.FirstOrDefault();
        await _save();
    }

    /// <summary>Adds files to the chosen list, or to a first list when there is none yet.</summary>
    public async Task AddFilesAsync(IEnumerable<string> files)
    {
        if (Find(SelectedList) is not { } list)
        {
            list = new MusicList { Name = Loc.T("Music") };
            _settings.MusicLists.Add(list);
            Lists.Add(list.Name);
            SelectedList = list.Name;
        }

        foreach (var file in files.Distinct(StringComparer.Ordinal).Where(f => !list.Files.Contains(f, StringComparer.Ordinal)).ToArray())
        {
            list.Files.Add(file);
            Tracks.Add(new MusicTrack(file));
        }

        await _save();
    }

    [RelayCommand]
    private async Task RemoveTrackAsync(MusicTrack? track)
    {
        if (track is not null && Find(SelectedList) is { } list && list.Files.Remove(track.Path))
        {
            Tracks.Remove(track);
            await _save();
        }
    }

    public void Dispose() => Playback.Dispose();
}
