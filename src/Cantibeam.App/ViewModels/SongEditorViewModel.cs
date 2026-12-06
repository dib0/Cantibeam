using Cantibeam.App.Services;
using System.Collections.ObjectModel;
using Cantibeam.Core.Lyrics;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;
using Cantibeam.Core.Themes;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.App.ViewModels;

public sealed partial class TranslationEntry : ObservableObject
{
    [ObservableProperty]
    public partial string Language { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Lyrics { get; set; } = string.Empty;
}

/// <summary>Edits a copy of a song, with a live preview of how the lyrics will split into slides.</summary>
public sealed partial class SongEditorViewModel : ViewModelBase
{
    private readonly Song _original;

    public SongEditorViewModel(Song song, IEnumerable<Theme> themes)
    {
        ArgumentNullException.ThrowIfNull(song);
        _original = song;
        Title = song.Title;
        Author = song.Author;
        Lyrics = song.Lyrics;
        Ccli = song.Ccli;
        Copyright = song.Copyright;
        Year = song.Year;
        Publisher = song.Publisher;
        Key = song.Key;
        Capo = song.Capo;
        Notes = song.Notes;
        Sequence = song.Sequence;
        ThemeNames = [DefaultTheme, .. themes.Select(t => t.Name)];
        ThemeName = song.ThemeName ?? DefaultTheme;
        foreach (var (language, lyrics) in song.Translations)
        {
            Translations.Add(new TranslationEntry { Language = language, Lyrics = lyrics });
        }

        UpdatePreview();
    }

    public IReadOnlyList<string> ThemeNames { get; }

    public ObservableCollection<TranslationEntry> Translations { get; } = [];

    public ObservableCollection<Slide> PreviewSlides { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    public partial string Title { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Author { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Lyrics { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Ccli { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Copyright { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Year { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Publisher { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Key { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Capo { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Notes { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Sequence { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ThemeName { get; set; } = DefaultTheme;

    private static readonly string DefaultTheme = Loc.T("(default)");

    [ObservableProperty]
    public partial string SectionSummary { get; private set; } = string.Empty;

    public bool CanSave => !string.IsNullOrWhiteSpace(Title);

    partial void OnLyricsChanged(string value) => UpdatePreview();

    partial void OnSequenceChanged(string value) => UpdatePreview();

    private void UpdatePreview()
    {
        var song = new Song { Title = Title, Lyrics = Lyrics, Sequence = Sequence };
        var slides = new SongItem(song).BuildSlides(new SlideOptions { ShowSongFooter = false });
        PreviewSlides.Clear();
        foreach (var slide in slides)
        {
            PreviewSlides.Add(slide);
        }

        var sections = LyricsParser.Parse(Lyrics);
        var keys = sections.Select(s => LyricsParser.SequenceKey(s.Title)).Where(k => k.Length > 0).Distinct().ToArray();
        SectionSummary = Loc.F("{0} sections, {1} slides", sections.Count, slides.Count) + (keys.Length > 0 ? Loc.F(". Sequence keys: {0}", string.Join(' ', keys)) : string.Empty);
    }

    public Song ToSong()
    {
        var song = _original.Clone();
        song.Title = Title.Trim();
        song.Author = Author.Trim();
        song.Lyrics = Lyrics.Replace("\r\n", "\n", StringComparison.Ordinal);
        song.Ccli = Ccli.Trim();
        song.Copyright = Copyright.Trim();
        song.Year = Year.Trim();
        song.Publisher = Publisher.Trim();
        song.Key = Key.Trim();
        song.Capo = Capo.Trim();
        song.Notes = Notes;
        song.Sequence = Sequence.Trim();
        song.ThemeName = ThemeName == DefaultTheme ? null : ThemeName;
        song.Translations = Translations
            .Where(t => !string.IsNullOrWhiteSpace(t.Language))
            .GroupBy(t => t.Language.Trim(), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Lyrics, StringComparer.Ordinal);
        return song;
    }
}
