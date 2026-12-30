using Cantibeam.Core.Lyrics;
using Cantibeam.Core.Songs;
using Cantibeam.Portal.Infrastructure;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Library;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.Portal.ViewModels;

/// <summary>
/// Editing a song the way the desktop app does: details, lyrics, reformatting into blocks and translations, with
/// automatic translation when the organisation has set up an AI service.
/// </summary>
public sealed partial class SongEditorViewModel(CurrentUser user, SongLibraryService songs) : ViewModelBase(user)
{
    /// <summary>The song being edited; a new one has an empty <see cref="Song.SyncId"/>.</summary>
    [ObservableProperty]
    public partial Song Song { get; set; } = new();

    [ObservableProperty]
    public partial bool CanTranslate { get; set; }

    /// <summary>Lines per block for reformatting.</summary>
    [ObservableProperty]
    public partial int LinesPerBlock { get; set; } = 4;

    [ObservableProperty]
    public partial bool FirstLineIsTitle { get; set; }

    /// <summary>The language a new translation is for, such as "Dutch".</summary>
    [ObservableProperty]
    public partial string NewLanguage { get; set; } = string.Empty;

    /// <summary>The languages to suggest for a translation: those the library uses, then common ones.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> Languages { get; set; } = [];

    /// <summary>The slides the lyrics give, in the order of sections, as the desktop app shows them.</summary>
    public IReadOnlyList<SongSection> Slides => Song.GetSectionsInSequence();

    /// <summary>True when the song is saved in the library (not new).</summary>
    public bool Exists => Song.SyncId != Guid.Empty;

    public int MinLines => LyricsFormatter.MinLines;

    public int MaxLines => LyricsFormatter.MaxLines;

    public Task LoadAsync(Guid? songId) => RunAsync(async id =>
    {
        Song = songId is { } existing ? await songs.GetAsync(id, existing).ConfigureAwait(false) : new Song();
        _saved = Snapshot(Song);
        CanTranslate = await songs.CanTranslateAsync(id).ConfigureAwait(false);
        Languages = await songs.TranslationLanguagesAsync(id).ConfigureAwait(false);
        SongBooks = await songs.SongBooksAsync(id).ConfigureAwait(false);
        (_ownWords, _wordsLanguage) = await songs.OwnWordsAsync(id).ConfigureAwait(false);
    });

    // The organisation's own words, added to the standard word list.
    private string _ownWords = string.Empty;
    private string _wordsLanguage = string.Empty;

    /// <summary>Writes the words of the word list as they are in that list: in the title, the lyrics and the translations.</summary>
    public void CorrectWords()
    {
        Error = null;
        var (corrected, fixes) = SongLibraryService.CorrectWords(Song, _ownWords, _wordsLanguage);
        if (fixes.Count == 0)
        {
            Status = PortalText.T("Every word is written as in the word list.");
            return;
        }

        _beforeWords = Song;
        CanUndoWords = true;
        Song = corrected;
        Status = PortalText.F("Corrected: {0}. Save to keep it.",
            string.Join(", ", fixes.Take(8).Select(f => f.Times > 1 ? $"{f.From} → {f.To} ({f.Times}×)" : $"{f.From} → {f.To}")) + (fixes.Count > 8 ? ", ..." : string.Empty));
    }

    private Song? _beforeWords;

    /// <summary>True after <see cref="CorrectWords"/> changed the song, until that is undone or the song is saved.</summary>
    [ObservableProperty]
    public partial bool CanUndoWords { get; set; }

    /// <summary>Gives the song back as it was before the last check of capitals; what was typed since goes too.</summary>
    public void UndoCorrectWords()
    {
        if (_beforeWords is { } before)
        {
            (Song, _beforeWords, CanUndoWords, Status) = (before, null, false, null);
        }
    }

    /// <summary>Library songs that look like the new song; set by <see cref="SaveAsync"/>, which then saves nothing.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<SongListItem> SimilarSongs { get; set; } = [];

    /// <summary>
    /// Saves the song. A new song that looks like songs already in the library is not saved but fills
    /// <see cref="SimilarSongs"/>, unless <paramref name="anyway"/> is true.
    /// </summary>
    public async Task<bool> SaveAsync(bool anyway = false)
    {
        if (string.IsNullOrWhiteSpace(Song.Title))
        {
            Error = PortalText.T("Enter a title.");
            return false;
        }

        if (!Exists && !anyway)
        {
            await RunAsync(async id => SimilarSongs = await songs.SimilarAsync(id, Song.Title, Song.Lyrics).ConfigureAwait(false)).ConfigureAwait(false);
            if (SimilarSongs.Count > 0)
            {
                return false;
            }
        }

        SimilarSongs = [];
        return await RunAsync(async id =>
        {
            Song.SyncId = await songs.SaveAsync(id, Song).ConfigureAwait(false);
            (_beforeWords, CanUndoWords) = (null, false);
            // The page shows the links as they are kept: "youtu.be/abc" became a full address.
            Song.Links = SongLinks.Clean(Song.Links);
            _saved = Snapshot(Song);
            OnPropertyChanged(nameof(Exists));
        }, "The song was saved.").ConfigureAwait(false);
    }

    public Task<bool> DeleteAsync() => RunAsync(async id =>
    {
        await songs.DeleteAsync(id, Song.SyncId).ConfigureAwait(false);
        _saved = Snapshot(Song); // Nothing is left to save.
    }, "The song was deleted.");

    // The song as last loaded or saved, to tell whether the page holds changes.
    private string _saved = Snapshot(new Song());

    /// <summary>The song books the library uses, as suggestions.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> SongBooks { get; set; } = [];

    /// <summary>True when the song on the page differs from the one last loaded or saved.</summary>
    public bool HasChanges => !string.Equals(Snapshot(Song), _saved, StringComparison.Ordinal);

    private static string Snapshot(Song song) => string.Join((char)1,
        [song.Title, song.Author, song.Lyrics, song.Ccli, song.Copyright, song.Year, song.Publisher, song.Key, song.Capo, song.Notes, song.Sequence, song.SongBook, song.SongNumber, song.Links,
            .. song.Translations.OrderBy(t => t.Key, StringComparer.Ordinal).SelectMany(t => new[] { t.Key, t.Value })]);

    /// <summary>Splits the lyrics and all translations into blocks of <see cref="LinesPerBlock"/> lines.</summary>
    public void Reformat()
    {
        Error = null;
        try
        {
            Song = SongLibraryService.Reformat(Song, LinesPerBlock, FirstLineIsTitle);
            Status = PortalText.T("The lyrics were reformatted. Save to keep them.");
        }
        catch (PortalException ex)
        {
            Error = PortalText.Message(ex);
        }
    }

    // A language the library or the list already has, in that spelling ("dutch" becomes "Dutch"), so one language keeps one name.
    private string Known(string language) =>
        Languages.FirstOrDefault(l => string.Equals(l, language, StringComparison.OrdinalIgnoreCase)) ?? language;

    /// <summary>Adds an empty translation for <see cref="NewLanguage"/>, to type in.</summary>
    public void AddTranslation()
    {
        var language = Known(NewLanguage.Trim());
        if (language.Length == 0 || Song.Translations.ContainsKey(language))
        {
            Error = PortalText.T("Enter a language that the song has no translation in yet.");
            return;
        }

        Song.Translations[language] = string.Empty;
        NewLanguage = string.Empty;
        OnPropertyChanged(nameof(Song));
    }

    /// <summary>Translates the lyrics into <see cref="NewLanguage"/> with the organisation's AI service.</summary>
    public Task TranslateAsync()
    {
        var language = Known(NewLanguage.Trim());
        return RunAsync(async id =>
        {
            Song.Translations[language] = await songs.TranslateAsync(id, Song, language).ConfigureAwait(false);
            NewLanguage = string.Empty;
            OnPropertyChanged(nameof(Song));
        }, "The translation was added. Check it, then save.");
    }

    public void RemoveTranslation(string language)
    {
        if (Song.Translations.Remove(language))
        {
            OnPropertyChanged(nameof(Song));
        }
    }

    /// <summary>Changes a translation's text (from the page's text area).</summary>
    public void SetTranslation(string language, string? text)
    {
        if (Song.Translations.ContainsKey(language))
        {
            Song.Translations[language] = text ?? string.Empty;
        }
    }
}
