using System.Collections.ObjectModel;
using Cantibeam.Ai;
using Cantibeam.App.Services;
using Cantibeam.Core.Settings;
using Cantibeam.Core.Songs;
using Cantibeam.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cantibeam.App.ViewModels;

/// <summary>A detail to look for, such as the author.</summary>
public sealed partial class DetailChoice(SongDetail detail, bool isChosen) : ObservableObject
{
    public SongDetail Detail => detail;

    public string Name => NameOf(detail);

    /// <summary>How many songs lack it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label))]
    public partial int Missing { get; set; }

    public string Label => $"{Name} ({Missing})";

    [ObservableProperty] public partial bool IsChosen { get; set; } = isChosen;

    public static string NameOf(SongDetail detail) => detail switch
    {
        SongDetail.Author => Loc.T("Author"),
        SongDetail.Ccli => Loc.T("CCLI number"),
        SongDetail.Copyright => Loc.T("Copyright"),
        SongDetail.Year => Loc.T("Year"),
        _ => Loc.T("Publisher"),
    };
}

/// <summary>A value found for a song, to be used or not; the user can change it.</summary>
public sealed partial class DetailSuggestion(FoundDetail found, bool fromCopy) : ObservableObject
{
    public Song Song => found.Song;

    public SongDetail Detail => found.Detail;

    public string Title => found.Song.Title;

    public string DetailName => DetailChoice.NameOf(found.Detail);

    public bool IsFromCopy => fromCopy;

    public string Source => fromCopy ? Loc.T("Another copy in the library") : Loc.T("AI service");

    [ObservableProperty] public partial string Value { get; set; } = found.Value;

    /// <summary>
    /// Ticked to be used. A CCLI number from the AI service is not ticked by itself: it goes in the licence report, and
    /// only SongSelect can tell whether it is right.
    /// </summary>
    [ObservableProperty] public partial bool IsChosen { get; set; } = fromCopy || found.Detail != SongDetail.Ccli;

    public override string ToString() => $"{Title}, {DetailName}: {Value}";
}

/// <summary>
/// Completes the details of the songs in the library: first from other copies of the same song, then, when the user asks
/// for it, with the AI service. The user goes through what was found before anything is saved, and what a song has stays.
/// </summary>
public sealed partial class SongDetailsViewModel : ViewModelBase
{
    private readonly SongRepository _songs;
    private readonly IDialogService _dialogs;
    private readonly AiConfig? _ai;
    private IReadOnlyList<Song> _all = [];
    private readonly HashSet<(long Song, SongDetail Detail)> _asked = [];

    public SongDetailsViewModel(SongRepository songs, IDialogService dialogs, AiConfig? ai)
    {
        _songs = songs;
        _dialogs = dialogs;
        _ai = ai;
        Choices = [.. SongDetails.All.Select(d => new DetailChoice(d, d is SongDetail.Author or SongDetail.Ccli or SongDetail.Copyright))];
        foreach (var choice in Choices)
        {
            choice.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(DetailChoice.IsChosen))
                {
                    Refresh();
                }
            };
        }
    }

    public IReadOnlyList<DetailChoice> Choices { get; }

    public ObservableCollection<DetailSuggestion> Suggestions { get; } = [];

    public bool HasSuggestions => Suggestions.Count > 0;

    public bool HasAi => _ai is not null;

    [ObservableProperty] public partial string Status { get; private set; } = string.Empty;

    private List<SongDetail> Wanted => [.. Choices.Where(c => c.IsChosen).Select(c => c.Detail)];

    // The songs the AI service can still be asked about: something is missing that was not found or asked before.
    private List<Song> ToAsk()
    {
        var wanted = Wanted;
        var found = Suggestions.Select(s => (s.Song.Id, s.Detail)).ToHashSet();
        return [.. _all.Where(s => wanted.Any(d => SongDetails.IsMissing(s, d) && !found.Contains((s.Id, d)) && !_asked.Contains((s.Id, d))))];
    }

    /// <summary>"Ask the AI service (120 songs)".</summary>
    public string AskText => Loc.F("Ask the AI service (songs: {0})", ToAsk().Count);

    [RelayCommand]
    private async Task LoadAsync()
    {
        Status = Loc.T("Comparing the songs...");
        _all = await _songs.GetAllAsync();
        foreach (var choice in Choices)
        {
            choice.Missing = _all.Count(s => SongDetails.IsMissing(s, choice.Detail));
        }

        var found = await Task.Run(() => SongDetails.FromCopies(_all));
        Suggestions.Clear();
        Add(found, fromCopy: true);
        Status = Found();
        Refresh();
    }

    private void Add(IEnumerable<FoundDetail> found, bool fromCopy)
    {
        foreach (var detail in found)
        {
            var suggestion = new DetailSuggestion(detail, fromCopy);
            suggestion.PropertyChanged += (_, _) => SaveCommand.NotifyCanExecuteChanged();
            Suggestions.Add(suggestion);
        }
    }

    private string Found() => Loc.F("Details found: {0}", Suggestions.Count);

    private void Refresh()
    {
        OnPropertyChanged(nameof(AskText));
        OnPropertyChanged(nameof(HasSuggestions));
        AskCommand.NotifyCanExecuteChanged();
        SaveCommand.NotifyCanExecuteChanged();
    }

    private bool CanAsk() => HasAi && ToAsk().Count > 0;

    /// <summary>Asks the AI service about the songs, some at a time. What was found stays when it is stopped or fails.</summary>
    [RelayCommand(CanExecute = nameof(CanAsk), IncludeCancelCommand = true)]
    private async Task AskAsync(CancellationToken cancellationToken)
    {
        var wanted = Wanted;
        var songs = ToAsk();
        var done = 0;
        var problem = string.Empty;
        try
        {
            foreach (var batch in songs.Chunk(SongDetailFinder.BatchSize))
            {
                Status = Loc.F("Asked about {0} of {1} songs. {2}", done, songs.Count, Found());
                Add(await SongDetailFinder.FindAsync(_ai!, batch, wanted, cancellationToken), fromCopy: false);
                OnPropertyChanged(nameof(HasSuggestions));
                _asked.UnionWith(batch.SelectMany(s => wanted.Select(d => (s.Id, d))));
                done += batch.Length;
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped by the user; the status says how far it got.
        }
        catch (AiException ex)
        {
            problem = ex.Message + " ";
        }

        Status = problem + Loc.F("Asked about {0} of {1} songs. {2}", done, songs.Count, Found());
        Refresh();
    }

    [RelayCommand]
    private void ChooseAll() => Choose(true);

    [RelayCommand]
    private void ChooseNone() => Choose(false);

    private void Choose(bool chosen)
    {
        foreach (var suggestion in Suggestions)
        {
            suggestion.IsChosen = chosen;
        }
    }

    /// <summary>Opens SongSelect with the song, to check a number.</summary>
    [RelayCommand]
    private async Task CheckAsync(DetailSuggestion suggestion)
    {
        try
        {
            await _dialogs.OpenWebPageAsync(MainWindowViewModel.SongSelectSearch(suggestion.Title));
        }
        catch (InvalidOperationException ex)
        {
            await _dialogs.ShowMessageAsync(Loc.T("Search on SongSelect"), ex.Message);
        }
    }

    private bool CanSave() => !AskCommand.IsRunning && Suggestions.Any(s => s.IsChosen);

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        var chosen = Suggestions.Where(s => s.IsChosen).ToList();
        if (chosen.FirstOrDefault(s => SongDetails.Clean(s.Detail, s.Value) is null) is { } wrong)
        {
            Status = Loc.F("This cannot be right: {0}", wrong);
            return;
        }

        var saved = 0;
        var changes = chosen.GroupBy(s => s.Song.Id).ToDictionary(g => g.Key, g => (Func<Song, bool>)(song =>
        {
            var changed = g.Count(s => SongDetails.Fill(song, s.Detail, s.Value));
            saved += changed > 0 ? 1 : 0;
            return changed > 0;
        }));
        try
        {
            await _songs.UpdateAsync(changes, []);
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException)
        {
            Status = Loc.F("The songs could not be saved: {0}", ex.Message);
            return;
        }

        // What was not ticked stays in the list, for another look.
        var left = Suggestions.Where(s => !s.IsChosen).ToList();
        await LoadAsync();
        foreach (var suggestion in left.Where(l => !Suggestions.Any(s => s.Song.Id == l.Song.Id && s.Detail == l.Detail)))
        {
            Suggestions.Add(suggestion);
        }

        Status = Loc.F("Songs completed: {0}", saved);
        Refresh();
    }
}
