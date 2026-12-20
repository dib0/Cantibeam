using Cantibeam.Core.Schedules;

namespace Cantibeam.App.ViewModels;

// Every translation of the live song for the phones, so each phone can show the one it reads.
public sealed partial class MainWindowViewModel
{
    private (object? Item, object? Song, string? Verses, int Slides, Core.Schedules.SlideOptions? Options) _phoneTranslationsKey;
    private (IReadOnlyList<string> Names, IReadOnlyList<Dictionary<string, IEnumerable<string>>> PerSlide) _phoneTranslations = ([], []);

    /// <summary>
    /// The names of the live song's translations, and for every live slide the lines of each translation under it,
    /// laid out as the projector would lay them out. Built again only when the live song or its slides change.
    /// </summary>
    private (IReadOnlyList<string> Names, IReadOnlyList<Dictionary<string, IEnumerable<string>>> PerSlide) PhoneTranslations()
    {
        // The parts of sheet music are not the slides of the words.
        if (Live.Item is not SongItem { Song.Translations.Count: > 0, ShowSheetMusic: false } song)
        {
            return ([], []);
        }

        var options = SlideOptions();
        var key = ((object?)song, (object?)song.Song, song.Verses, Live.Slides.Count, (Core.Schedules.SlideOptions?)options);
        if (key == _phoneTranslationsKey)
        {
            return _phoneTranslations;
        }

        var names = song.Song.Translations.Keys.Order(StringComparer.CurrentCulture).ToList();
        var perSlide = Enumerable.Range(0, Live.Slides.Count).Select(_ => new Dictionary<string, IEnumerable<string>>(StringComparer.Ordinal)).ToList();
        foreach (var name in names)
        {
            var slides = new SongItem(song.Song) { Translation = name, Verses = song.Verses }.BuildSlides(options);
            for (var i = 0; i < perSlide.Count && i < slides.Count; i++)
            {
                perSlide[i][name] = [.. slides[i].TranslationLines.Select(l => Core.Lyrics.InlineFormat.Strip(SlideFields.Expand(l, Stage.FieldValue)))];
            }
        }

        _phoneTranslationsKey = key;
        _phoneTranslations = (names, perSlide);
        return _phoneTranslations;
    }
}
