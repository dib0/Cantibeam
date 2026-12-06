using Cantibeam.App.Services;
using Cantibeam.Core.Lyrics;
using Cantibeam.Core.Songs;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.App.ViewModels;

/// <summary>Options for printing song sheets: with or without chords, and (for one song) a transposition.</summary>
public sealed partial class SongSheetViewModel : ViewModelBase
{
    private readonly IReadOnlyList<Song> _songs;

    public SongSheetViewModel(IReadOnlyList<Song> songs)
    {
        _songs = songs;
        HasChords = songs.Any(s => SongSheet.Create(s).HasChords);
        IncludeChords = HasChords;
    }

    public string Heading => _songs.Count == 1 ? _songs[0].Title : Loc.F("{0} songs", _songs.Count);

    /// <summary>Transposing only makes sense for a single song in a known key or with chords.</summary>
    public bool CanTranspose => _songs.Count == 1 && HasChords;

    public bool HasChords { get; }

    [ObservableProperty]
    public partial bool IncludeChords { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KeyText))]
    public partial decimal? Transpose { get; set; } = 0;

    public string KeyText
    {
        get
        {
            if (_songs.Count != 1 || string.IsNullOrWhiteSpace(_songs[0].Key))
            {
                return string.Empty;
            }

            var key = _songs[0].Key.Trim();
            var steps = Semitones;
            return steps == 0 ? Loc.F("Key: {0}", key) : Loc.F("Key: {0} → {1}", key, ChordTransposer.TransposeKey(key, steps));
        }
    }

    public int Semitones => (int)Math.Clamp(Transpose ?? 0, -11, 11);

    public IReadOnlyList<SongSheet> BuildSheets() =>
        [.. _songs.Select(s => SongSheet.Create(s, CanTranspose ? Semitones : 0, IncludeChords))];
}
