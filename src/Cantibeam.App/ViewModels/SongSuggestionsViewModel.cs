using System.Collections.ObjectModel;
using Cantibeam.Ai;
using Cantibeam.App.Services;
using Cantibeam.Core.Settings;
using Cantibeam.Core.Songs;
using Cantibeam.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cantibeam.App.ViewModels;

/// <summary>A song of the library that fits the theme, with the AI service's reason.</summary>
public sealed partial class SuggestedSong(Song song, string reason) : ObservableObject
{
    public Song Song => song;

    public string Title => song.Title;

    /// <summary>The song book and number, and the author, as far as known.</summary>
    public string Detail { get; } = string.Join(" · ", new[] { song.Reference, song.Author }.Where(t => !string.IsNullOrWhiteSpace(t)));

    public bool HasDetail => Detail.Length > 0;

    public string Reason => reason;

    public bool HasReason => reason.Length > 0;

    /// <summary>Whether it was put in the schedule from this window.</summary>
    [ObservableProperty] public partial bool IsAdded { get; set; }

    public override string ToString() => Title;
}

/// <summary>
/// Library > Suggest songs for a theme: the AI service from the options chooses, from the songs in the library, the
/// ones that fit a theme; each can be put in the schedule.
/// </summary>
public sealed partial class SongSuggestionsViewModel : ViewModelBase
{
    private readonly SongRepository _songs;
    private readonly AiConfig _ai;
    private readonly Action<Song> _add;

    /// <param name="songs">The library to choose from.</param>
    /// <param name="ai">The AI service from the options.</param>
    /// <param name="add">Puts a song in the schedule.</param>
    public SongSuggestionsViewModel(SongRepository songs, AiConfig ai, Action<Song> add)
    {
        _songs = songs;
        _ai = ai;
        _add = add;
    }

    /// <summary>What the service is about, such as "Forgiveness" or "Psalm 23".</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SuggestCommand))]
    public partial string Theme { get; set; } = string.Empty;

    /// <summary>More wishes, such as "for children" or "also a song for after the sermon".</summary>
    [ObservableProperty] public partial string Extra { get; set; } = string.Empty;

    [ObservableProperty] public partial string Status { get; private set; } = string.Empty;

    public ObservableCollection<SuggestedSong> Suggestions { get; } = [];

    public bool HasSuggestions => Suggestions.Count > 0;

    private bool CanSuggest() => !string.IsNullOrWhiteSpace(Theme);

    /// <summary>Asks the AI service which songs of the library fit the theme.</summary>
    [RelayCommand(CanExecute = nameof(CanSuggest), IncludeCancelCommand = true)]
    private async Task SuggestAsync(CancellationToken cancellationToken)
    {
        Suggestions.Clear();
        OnPropertyChanged(nameof(HasSuggestions));
        Status = Loc.T("Reading the song library...");
        try
        {
            var all = await _songs.GetAllAsync(cancellationToken);
            if (all.Count == 0)
            {
                Status = Loc.T("The library has no songs yet.");
                return;
            }

            Status = Loc.F("Songs sent to the AI service: {0}. Waiting for the answer...", Math.Min(all.Count, SongSuggester.BatchSize));
            var language = Loc.Languages.FirstOrDefault(l => l.Code == Loc.Current)?.Name ?? "English";
            var progress = new Progress<int>(done =>
            {
                if (done < all.Count)
                {
                    Status = Loc.F("Songs looked at: {0} of {1}...", done, all.Count);
                }
            });
            var found = await SongSuggester.SuggestAsync(_ai, Theme, Extra, [.. all.Select(SongSuggester.Candidate)], language, SongSuggester.DefaultCount, progress, cancellationToken);
            foreach (var suggestion in found)
            {
                Suggestions.Add(new SuggestedSong(all[suggestion.Index], suggestion.Reason));
            }

            Status = found.Count == 0 ? Loc.T("No songs in the library fit this theme.") : Loc.F("Songs suggested: {0}", found.Count);
        }
        catch (OperationCanceledException)
        {
            Status = Loc.T("Stopped.");
        }
        catch (AiException ex)
        {
            Status = ex.Message;
        }

        OnPropertyChanged(nameof(HasSuggestions));
    }

    /// <summary>Puts a suggested song at the end of the schedule.</summary>
    [RelayCommand]
    private void Add(SuggestedSong? suggestion)
    {
        if (suggestion is null)
        {
            return;
        }

        _add(suggestion.Song);
        suggestion.IsAdded = true;
        Status = Loc.F("Added to the schedule: {0}", suggestion.Title);
    }
}
