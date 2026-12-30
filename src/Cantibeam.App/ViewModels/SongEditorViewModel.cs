using System.Collections.ObjectModel;
using Cantibeam.Ai;
using Cantibeam.App.Services;
using Cantibeam.Core.Lyrics;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Settings;
using Cantibeam.Core.Songs;
using Cantibeam.Core.Themes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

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
    private readonly AiConfig? _ai;
    private readonly string _translationPrompt;

    /// <param name="ai">The AI service for Auto translate and Detect sections; null hides those buttons.</param>
    /// <param name="translationPrompt">The instructions for translating; null uses the default.</param>
    /// <param name="songBooks">The song books the library uses, as suggestions.</param>
    public SongEditorViewModel(Song song, IEnumerable<Theme> themes, AiConfig? ai = null, string? translationPrompt = null, IEnumerable<string>? songBooks = null, string? ownWords = null, string? wordsLanguage = null)
    {
        ArgumentNullException.ThrowIfNull(song);
        _original = song;
        _words = new WordList(ownWords, wordsLanguage ?? Loc.Current);
        _ai = ai;
        _translationPrompt = translationPrompt ?? LyricsTranslator.DefaultPrompt;
        Title = song.Title;
        Author = song.Author;
        Lyrics = song.Lyrics;
        Ccli = song.Ccli;
        Copyright = song.Copyright;
        Year = song.Year;
        Publisher = song.Publisher;
        SongBook = song.SongBook;
        SongNumber = song.SongNumber;
        SongBooks = [.. (songBooks ?? []).Concat(SongReference.CommonBooks).Distinct(StringComparer.CurrentCultureIgnoreCase)];
        Key = song.Key;
        Capo = song.Capo;
        Notes = song.Notes;
        Links = song.Links.Replace("\n", Environment.NewLine, StringComparison.Ordinal);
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

    /// <summary>The song book, such as "Opwekking".</summary>
    [ObservableProperty]
    public partial string SongBook { get; set; } = string.Empty;

    /// <summary>The number in the song book.</summary>
    [ObservableProperty]
    public partial string SongNumber { get; set; } = string.Empty;

    /// <summary>Song books to choose from: those in the library, then well-known ones.</summary>
    public IReadOnlyList<string> SongBooks { get; }

    [ObservableProperty]
    public partial string Key { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Capo { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Notes { get; set; } = string.Empty;

    /// <summary>Links to listen to the song or practise it, one web address per line.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    [NotifyPropertyChangedFor(nameof(LinksProblem))]
    public partial string Links { get; set; } = string.Empty;

    /// <summary>Says which line of <see cref="Links"/> is no web address; empty when all are.</summary>
    public string LinksProblem => SongLinks.FirstInvalid(Links) is { } line ? Loc.F("This is not a web address: {0}", line) : string.Empty;

    [ObservableProperty]
    public partial string Sequence { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ThemeName { get; set; } = DefaultTheme;

    private static readonly string DefaultTheme = Loc.T("(default)");

    [ObservableProperty]
    public partial string SectionSummary { get; private set; } = string.Empty;

    // ---- A song of the schedule ----

    /// <summary>True when the schedule's copy of the song is edited, so the library changes only when asked.</summary>
    [ObservableProperty]
    public partial bool IsForSchedule { get; private set; }

    /// <summary>True to save the song in the library too, not in the schedule only.</summary>
    [ObservableProperty]
    public partial bool AlsoInLibrary { get; set; }

    [ObservableProperty]
    public partial string AlsoInLibraryText { get; private set; } = string.Empty;

    /// <summary>Edits the schedule's copy of the song; <paramref name="isInLibrary"/> when the library has the song.</summary>
    public void UseForSchedule(bool isInLibrary)
    {
        IsForSchedule = true;
        AlsoInLibraryText = isInLibrary ? Loc.T("Change the song in the library too") : Loc.T("Add the song to the library too");
    }

    public bool CanSave => !string.IsNullOrWhiteSpace(Title) && SongLinks.FirstInvalid(Links) is null;

    // ---- Auto translate ----

    /// <summary>True when an AI service is set up in the options.</summary>
    public bool CanUseAi => _ai is not null;

    /// <summary>The interface languages, in their own names; any other language can be typed.</summary>
    public IReadOnlyList<string> AutoTranslateLanguages { get; } = [.. Loc.Languages.Select(l => l.Name)];

    public string AutoTranslateLanguageHint { get; } = Loc.T("Language");

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AutoTranslateCommand))]
    public partial string AutoTranslateLanguage { get; set; } = string.Empty;

    [ObservableProperty] public partial string AutoTranslateStatus { get; private set; } = string.Empty;

    [ObservableProperty] public partial bool AutoTranslateFailed { get; private set; }

    private bool CanRunAutoTranslate() => _ai is not null && !string.IsNullOrWhiteSpace(AutoTranslateLanguage);

    /// <summary>
    /// Translates the lyrics into <see cref="AutoTranslateLanguage"/>. The result replaces the lyrics of a
    /// translation with that name, or is added as a new one.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRunAutoTranslate), IncludeCancelCommand = true)]
    private async Task AutoTranslateAsync(CancellationToken cancellationToken)
    {
        if (_ai is null)
        {
            return;
        }

        var language = AutoTranslateLanguage.Trim();
        AutoTranslateFailed = false;
        AutoTranslateStatus = Loc.F("Translating into {0}...", language);
        try
        {
            var lyrics = await LyricsTranslator.TranslateAsync(_ai, _translationPrompt, Lyrics, language, Title, Author, cancellationToken);
            var entry = Translations.FirstOrDefault(t => string.Equals(t.Language.Trim(), language, StringComparison.OrdinalIgnoreCase));
            if (entry is null)
            {
                Translations.Add(new TranslationEntry { Language = language, Lyrics = lyrics });
            }
            else
            {
                entry.Lyrics = lyrics;
            }

            AutoTranslateStatus = Loc.F("Translated into {0}. Check the translation before you use it.", language);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            AutoTranslateStatus = Loc.T("Translation stopped.");
        }
        catch (AiException ex)
        {
            AutoTranslateFailed = true;
            AutoTranslateStatus = ex.Message;
        }
    }

    // ---- Detect sections ----

    private (string Lyrics, string Sequence)? _beforeDetect;

    [ObservableProperty] public partial string DetectSectionsStatus { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UndoDetectSectionsCommand))]
    public partial bool CanUndoDetectSections { get; private set; }

    private bool CanRunDetectSections() => _ai is not null;

    /// <summary>
    /// Asks the AI where the sections (verses, chorus, ...) start and what they are called, and suggests a
    /// sequence. The words stay exactly as they are: only title lines and blank lines change.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRunDetectSections), IncludeCancelCommand = true)]
    private async Task DetectSectionsAsync(CancellationToken cancellationToken)
    {
        if (_ai is null)
        {
            return;
        }

        DetectSectionsStatus = Loc.T("Detecting sections...");
        try
        {
            var result = await SectionDetector.DetectAsync(_ai, Lyrics, cancellationToken);
            _beforeDetect = (Lyrics, Sequence);
            Lyrics = result.Lyrics;
            if (result.Sequence.Length > 0)
            {
                Sequence = result.Sequence;
            }

            CanUndoDetectSections = true;
            DetectSectionsStatus = result.Sequence.Length > 0
                ? Loc.F("Sections found: {0}. The sequence is now {1}. Check them before you save.", result.SectionCount, result.Sequence)
                : Loc.F("Sections found: {0}. Check them before you save.", result.SectionCount);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            DetectSectionsStatus = Loc.T("Stopped.");
        }
        catch (AiException ex)
        {
            DetectSectionsStatus = ex.Message;
        }
    }

    [RelayCommand(CanExecute = nameof(CanUndoDetectSections))]
    private void UndoDetectSections()
    {
        if (_beforeDetect is { } before)
        {
            Lyrics = before.Lyrics;
            Sequence = before.Sequence;
        }

        _beforeDetect = null;
        CanUndoDetectSections = false;
        DetectSectionsStatus = Loc.T("The lyrics are back as they were.");
    }

    // ---- Capitals and spelling ----

    private readonly WordList _words;
    private (string Title, string Lyrics, (TranslationEntry Entry, string Lyrics)[] Translations)? _beforeWords;

    /// <summary>What the last check of the words did.</summary>
    [ObservableProperty] public partial string CorrectWordsStatus { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UndoCorrectWordsCommand))]
    public partial bool CanUndoCorrectWords { get; private set; }

    /// <summary>
    /// Writes the words of the word list (the standard list and the church's own words from the options) as they
    /// are in that list: in the title, the lyrics and the translations. Chords, formatting and comments stay.
    /// </summary>
    [RelayCommand]
    private void CorrectWords()
    {
        var before = (Title, Lyrics, Translations.Select(t => (t, t.Lyrics)).ToArray());
        var fixes = new List<WordFix>();
        string Corrected(string text)
        {
            var (corrected, found) = _words.Correct(text);
            fixes.AddRange(found);
            return corrected;
        }

        Title = Corrected(Title);
        Lyrics = Corrected(Lyrics);
        foreach (var translation in Translations)
        {
            translation.Lyrics = Corrected(translation.Lyrics);
        }

        if (fixes.Count == 0)
        {
            CorrectWordsStatus = Loc.T("Every word is written as in the word list.");
            return;
        }

        _beforeWords = before;
        CanUndoCorrectWords = true;
        var words = fixes.GroupBy(f => (f.From, f.To)).Select(g => (g.Key.From, g.Key.To, Times: g.Sum(f => f.Times))).OrderByDescending(f => f.Times).ThenBy(f => f.From, StringComparer.OrdinalIgnoreCase).ToList();
        CorrectWordsStatus = Loc.F("Corrected: {0}. Check the lyrics before you save.",
            string.Join(", ", words.Take(8).Select(f => f.Times > 1 ? $"{f.From} → {f.To} ({f.Times}×)" : $"{f.From} → {f.To}")) + (words.Count > 8 ? ", ..." : string.Empty));
    }

    [RelayCommand(CanExecute = nameof(CanUndoCorrectWords))]
    private void UndoCorrectWords()
    {
        if (_beforeWords is { } before)
        {
            (Title, Lyrics) = (before.Title, before.Lyrics);
            foreach (var (entry, lyrics) in before.Translations)
            {
                entry.Lyrics = lyrics;
            }
        }

        _beforeWords = null;
        CanUndoCorrectWords = false;
        CorrectWordsStatus = string.Empty;
    }

    // ---- Reformat ----

    private (string Lyrics, (TranslationEntry Entry, string Lyrics)[] Translations)? _beforeReformat;

    /// <summary>The block sizes on offer: lines per block.</summary>
    public IReadOnlyList<int> ReformatLineCounts { get; } = [2, 3, 4, 5];

    [ObservableProperty] public partial int ReformatLines { get; set; } = 2;

    /// <summary>True to keep the first line on its own block, as the song's title.</summary>
    [ObservableProperty] public partial bool ReformatWithTitle { get; set; }

    [ObservableProperty] public partial string ReformatStatus { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UndoReformatCommand))]
    public partial bool CanUndoReformat { get; private set; }

    /// <summary>
    /// Removes every blank line and puts them back after each <see cref="ReformatLines"/> lines, with each section
    /// starting a new block. Translations are laid out the same way, as they have the same structure.
    /// </summary>
    [RelayCommand]
    private void Reformat()
    {
        _beforeReformat = (Lyrics, [.. Translations.Select(t => (t, t.Lyrics))]);
        Lyrics = LyricsFormatter.Reformat(Lyrics, ReformatLines, ReformatWithTitle);
        foreach (var translation in Translations)
        {
            translation.Lyrics = LyricsFormatter.Reformat(translation.Lyrics, ReformatLines, ReformatWithTitle);
        }

        CanUndoReformat = true;
        ReformatStatus = Translations.Count > 0
            ? Loc.F("Reformatted, with the translations ({0}). Check them before you save.", Translations.Count)
            : Loc.T("Reformatted. Check the lyrics before you save.");
    }

    [RelayCommand(CanExecute = nameof(CanUndoReformat))]
    private void UndoReformat()
    {
        if (_beforeReformat is { } before)
        {
            Lyrics = before.Lyrics;
            foreach (var (entry, lyrics) in before.Translations)
            {
                entry.Lyrics = lyrics;
            }
        }

        _beforeReformat = null;
        CanUndoReformat = false;
        ReformatStatus = Loc.T("The lyrics are back as they were.");
    }

    partial void OnLyricsChanged(string value) => UpdatePreview();

    partial void OnSequenceChanged(string value) => UpdatePreview();

    private void UpdatePreview()
    {
        var song = new Song { Title = Title, Lyrics = InlineChords.FromTyped(Lyrics), Sequence = Sequence };
        var slides = new SongItem(song).BuildSlides(new SlideOptions { ShowSongFooter = false });
        PreviewSlides.Clear();
        foreach (var slide in slides)
        {
            PreviewSlides.Add(slide);
        }

        var sections = LyricsParser.Parse(song.Lyrics);
        var keys = sections.Select(s => LyricsParser.SequenceKey(s.Title)).Where(k => k.Length > 0).Distinct().ToArray();
        SectionSummary = Loc.F("Sections: {0}, slides: {1}", sections.Count, slides.Count) + (keys.Length > 0 ? Loc.F(". Sequence keys: {0}", string.Join(' ', keys)) : string.Empty);
    }

    public Song ToSong()
    {
        var song = _original.Clone();
        song.Title = Title.Trim();
        song.Author = Author.Trim();
        // Chords typed inline ([G]Amazing) are stored as a chord line above the words, as everywhere else.
        song.Lyrics = InlineChords.FromTyped(Lyrics.Replace("\r\n", "\n", StringComparison.Ordinal));
        song.Ccli = Ccli.Trim();
        song.Copyright = Copyright.Trim();
        song.Year = Year.Trim();
        song.Publisher = Publisher.Trim();
        song.SongBook = SongBook.Trim();
        song.SongNumber = SongNumber.Trim();
        song.Key = Key.Trim();
        song.Capo = Capo.Trim();
        song.Notes = Notes;
        song.Links = SongLinks.Clean(Links);
        song.Sequence = Sequence.Trim();
        song.ThemeName = ThemeName == DefaultTheme ? null : ThemeName;
        song.Translations = Translations
            .Where(t => !string.IsNullOrWhiteSpace(t.Language))
            .GroupBy(t => t.Language.Trim(), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Lyrics, StringComparer.Ordinal);
        return song;
    }
}
