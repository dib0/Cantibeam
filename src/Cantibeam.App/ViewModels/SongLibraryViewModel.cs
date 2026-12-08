using System.Collections.ObjectModel;
using Cantibeam.App.Services;
using Cantibeam.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.App.ViewModels;

/// <summary>Song search. Queries run off the UI thread, debounced, and stale results are discarded.</summary>
public sealed partial class SongLibraryViewModel : ViewModelBase, IDisposable
{
    private readonly SongRepository _songs;
    private readonly Debouncer _debouncer = new(TimeSpan.FromMilliseconds(120));

    public SongLibraryViewModel(SongRepository songs)
    {
        _songs = songs;
        _songs.SongsChanged += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = RefreshAsync());
    }

    public ObservableCollection<SongSummary> Results { get; } = [];

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial SongSummary? SelectedSong { get; set; }

    [ObservableProperty]
    public partial string ResultSummary { get; private set; } = string.Empty;

    /// <summary>True when the library has no songs at all (not merely no search matches).</summary>
    [ObservableProperty]
    public partial bool IsLibraryEmpty { get; private set; }

    partial void OnSearchTextChanged(string value) => _ = _debouncer.RunAsync(SearchAsync);

    public Task RefreshAsync() => SearchAsync(CancellationToken.None);

    private async Task SearchAsync(CancellationToken cancellationToken)
    {
        var query = SearchText;
        var results = string.IsNullOrWhiteSpace(query)
            ? await _songs.GetAllSummariesAsync(cancellationToken)
            : await _songs.SearchAsync(query, cancellationToken: cancellationToken);
        if (cancellationToken.IsCancellationRequested || query != SearchText)
        {
            return;
        }

        var selectedId = SelectedSong?.Id;
        Results.Clear();
        foreach (var r in results)
        {
            Results.Add(r);
        }

        SelectedSong = Results.FirstOrDefault(r => r.Id == selectedId) ?? (string.IsNullOrWhiteSpace(query) ? null : Results.FirstOrDefault());
        ResultSummary = (string.IsNullOrWhiteSpace(query), Results.Count) switch
        {
            (true, 1) => Loc.T("1 song"),
            (true, var n) => Loc.F("{0} songs", n),
            (false, 1) => Loc.T("1 match"),
            (false, var n) => Loc.F("{0} matches", n),
        };
        if (string.IsNullOrWhiteSpace(query))
        {
            IsLibraryEmpty = Results.Count == 0;
        }
    }

    public void Dispose() => _debouncer.Dispose();
}
