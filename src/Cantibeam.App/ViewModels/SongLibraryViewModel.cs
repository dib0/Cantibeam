using System.Collections.ObjectModel;
using Cantibeam.App.Services;
using Cantibeam.Core.Lyrics;
using Cantibeam.Core.Songs;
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

    /// <summary>The selected song, shown below the list so the right one is picked; null when none is selected.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreview))]
    public partial SongPreview? Preview { get; private set; }

    public bool HasPreview => Preview is not null;

    /// <summary>The loading of the preview (tests wait for it).</summary>
    public Task PreviewLoading { get; private set; } = Task.CompletedTask;

    private int _previewVersion;

    partial void OnSelectedSongChanged(SongSummary? value) => PreviewLoading = LoadPreviewAsync(value);

    private async Task LoadPreviewAsync(SongSummary? summary)
    {
        var version = ++_previewVersion;
        if (summary is null)
        {
            Preview = null;
            return;
        }

        var song = await _songs.GetAsync(summary.Id);
        if (version == _previewVersion)
        {
            Preview = song is null ? null : SongPreview.Of(song);
        }
    }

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

/// <summary>What the library shows of a song to check it: who wrote it and its lyrics, section by section, without chords.</summary>
public sealed record SongPreview(string Title, string Details, IReadOnlyList<SongSection> Sections)
{
    public static SongPreview Of(Song song)
    {
        var details = new List<string>();
        if (!string.IsNullOrWhiteSpace(song.Author))
        {
            details.Add(song.Author.Trim());
        }

        if (!string.IsNullOrWhiteSpace(song.Ccli))
        {
            details.Add("CCLI " + song.Ccli.Trim());
        }

        if (!string.IsNullOrWhiteSpace(song.Key))
        {
            details.Add(Loc.F("Key {0}", song.Key.Trim()));
        }

        if (song.Translations.Count > 0)
        {
            details.Add(Loc.F("Translations: {0}", string.Join(", ", song.Translations.Keys.Order(StringComparer.CurrentCultureIgnoreCase))));
        }

        return new SongPreview(song.Title, string.Join(" · ", details), LyricsParser.Parse(song.Lyrics));
    }
}
