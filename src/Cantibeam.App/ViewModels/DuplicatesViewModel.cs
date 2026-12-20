using Cantibeam.App.Services;
using Cantibeam.Core.Songs;
using Cantibeam.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cantibeam.App.ViewModels;

/// <summary>One of the copies of a song, to keep or to delete.</summary>
public sealed partial class DuplicateSong(Song song, string usage) : ObservableObject
{
    public Song Song => song;

    public string Title => song.Title;

    /// <summary>What tells the copies apart: author, book, CCLI number, translations, when it was changed and how often it was used.</summary>
    public string Details => string.Join(Environment.NewLine, new[]
    {
        song.Author,
        song.Reference,
        song.Ccli.Length > 0 ? Loc.F("CCLI {0}", song.Ccli) : string.Empty,
        string.Join(", ", song.Translations.Keys.Order(StringComparer.CurrentCultureIgnoreCase)),
        Loc.F("Changed on {0}", song.Modified.ToLocalTime().ToString("d", System.Globalization.CultureInfo.CurrentCulture)),
        usage,
    }.Where(l => !string.IsNullOrWhiteSpace(l)));

    public string Lyrics => song.Lyrics;

    [ObservableProperty] public partial bool IsKept { get; set; } = true;

    public override string ToString() => $"{Title}: {Details.ReplaceLineEndings(", ")}";
}

/// <summary>Songs that are probably the same one.</summary>
public sealed partial class DuplicateGroup(DuplicateReason reason, IReadOnlyList<DuplicateSong> songs) : ObservableObject
{
    public IReadOnlyList<DuplicateSong> Songs => songs;

    public string Reason => reason switch
    {
        DuplicateReason.SameLyrics => Loc.T("The same lyrics"),
        DuplicateReason.SameCcli => Loc.T("The same CCLI number"),
        _ => Loc.T("Mostly the same lyrics"),
    };

    /// <summary>Keeps one copy and marks the others to be deleted.</summary>
    [RelayCommand]
    public void KeepOnly(DuplicateSong kept)
    {
        foreach (var song in songs)
        {
            song.IsKept = song == kept;
        }
    }
}

/// <summary>Shows the songs that are in the library more than once; the user chooses which to keep. Nothing is marked by itself.</summary>
public sealed partial class DuplicatesViewModel(SongRepository songs, IDialogService dialogs) : ViewModelBase
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGroups))]
    public partial IReadOnlyList<DuplicateGroup> Groups { get; private set; } = [];

    public bool HasGroups => Groups.Count > 0;

    [ObservableProperty] public partial string Status { get; private set; } = string.Empty;

    /// <summary>Gives the copy that stays what it lacks and the deleted ones have.</summary>
    [ObservableProperty] public partial bool FillMissing { get; set; } = true;

    private IEnumerable<DuplicateSong> Marked => Groups.SelectMany(g => g.Songs).Where(s => !s.IsKept);

    [RelayCommand]
    private async Task LoadAsync()
    {
        Status = Loc.T("Comparing the songs...");
        var all = await songs.GetAllAsync();
        var found = await Task.Run(() => SongDuplicates.Find(all));
        var uses = (await songs.GetUsesAsync(DateTimeOffset.MinValue, DateTimeOffset.MaxValue)).Where(u => u.SongId is not null).ToLookup(u => u.SongId!.Value);
        Groups = [.. found.Select(g => new DuplicateGroup(g.Reason, [.. g.Songs.Select(s => new DuplicateSong(s, Usage([.. uses[s.Id]])))]))];
        foreach (var song in Groups.SelectMany(g => g.Songs))
        {
            song.PropertyChanged += (_, _) => Count();
        }

        Count();

        static string Usage(List<SongUse> uses) => uses.Count == 0
            ? Loc.T("Not used yet")
            : Loc.F("Times used: {0}, last on {1}", uses.Count, uses.Max(u => u.UsedAt).ToLocalTime().ToString("d", System.Globalization.CultureInfo.CurrentCulture));
    }

    private void Count()
    {
        var marked = Marked.Count();
        Status = !HasGroups ? Loc.T("No songs are in the library more than once.")
            : Groups.Any(g => g.Songs.All(s => !s.IsKept)) ? Loc.T("Keep at least one song of every group.")
            : marked > 0 ? Loc.F("Songs to delete: {0}", marked)
            : Loc.F("Songs that are there more than once: {0}", Groups.Count);
        DeleteCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Keeps the most complete copy of every group, and the copies with words or chords that it lacks.</summary>
    [RelayCommand]
    private void KeepMostComplete()
    {
        var stay = 0;
        foreach (var group in Groups)
        {
            var best = group.Songs[0];
            foreach (var song in group.Songs)
            {
                song.IsKept = song == best || !SongDuplicates.Covers(best.Song, song.Song);
                stay += song != best && song.IsKept ? 1 : 0;
            }
        }

        if (stay > 0)
        {
            Status += ". " + Loc.F("Kept because their words or chords differ: {0}", stay);
        }
    }

    [RelayCommand]
    private void KeepAll()
    {
        foreach (var song in Groups.SelectMany(g => g.Songs))
        {
            song.IsKept = true;
        }
    }

    private bool CanDelete() => Marked.Any() && Groups.All(g => g.Songs.Any(s => s.IsKept));

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private async Task DeleteAsync()
    {
        var marked = Marked.Select(s => s.Song.Id).ToList();
        var title = Loc.T("Delete duplicate songs");
        if (!await dialogs.ConfirmAsync(title,
                Loc.F("Songs that will be deleted from the library: {0}. This cannot be undone. Schedules that use them keep their own copy.", marked.Count), Loc.T("Delete")))
        {
            return;
        }

        try
        {
            var changes = new Dictionary<long, Func<Song, bool>>();
            var sheets = new List<(Guid Song, string File)>();
            foreach (var group in Groups.Where(g => FillMissing && g.Songs.Any(s => !s.IsKept)))
            {
                var copies = group.Songs.Where(s => !s.IsKept).Select(s => s.Song).ToList();
                string? sheet = null;
                foreach (var copy in copies)
                {
                    sheet ??= await songs.SheetMusicAsync(copy.SyncId);
                }

                foreach (var kept in group.Songs.Where(s => s.IsKept).Select(s => s.Song))
                {
                    changes[kept.Id] = song => SongDuplicates.FillMissing(song, copies);
                    if (sheet is not null && await songs.SheetMusicAsync(kept.SyncId) is null)
                    {
                        // For one song only: choosing other sheet music deletes the file.
                        sheets.Add((kept.SyncId, sheet));
                        sheet = null;
                    }
                }
            }

            var stay = Groups.Where(g => g.Songs.Any(s => !s.IsKept)).SelectMany(g => g.Songs).Where(s => s.IsKept).Select(s => s.Song.Id).ToList();
            if (!await songs.UpdateAsync(changes, marked, stay))
            {
                await LoadAsync();
                Status = Loc.T("The song library changed in the meantime and nothing was deleted. Look at the songs again.");
                return;
            }

            foreach (var (song, file) in sheets)
            {
                await songs.SetSheetMusicAsync(song, file);
            }
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException)
        {
            await dialogs.ShowMessageAsync(title, Loc.F("The songs could not be deleted: {0}", ex.Message));
            return;
        }

        await LoadAsync();
        Status = Loc.F("Songs deleted: {0}", marked.Count) + (HasGroups ? ". " + Status : string.Empty);
    }
}
