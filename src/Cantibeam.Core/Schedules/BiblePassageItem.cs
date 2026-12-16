using Cantibeam.Core.Bible;

namespace Cantibeam.Core.Schedules;

public sealed record PassageVerse(int Chapter, int Verse, string Text);

/// <summary>A Bible passage. Verses are copied in so the schedule works without the Bible file.</summary>
public sealed class BiblePassageItem(string reference, string bibleName, IReadOnlyList<PassageVerse> verses) : ScheduleItem
{
    public string Reference { get; } = reference;
    public string BibleName { get; } = bibleName;
    public IReadOnlyList<PassageVerse> Verses { get; } = verses;

    public override ScheduleItemKind Kind => ScheduleItemKind.BiblePassage;

    /// <summary>A second translation shown beside the first; empty for none.</summary>
    public string SecondBibleName { get; init; } = string.Empty;

    /// <summary>The same verses in <see cref="SecondBibleName"/>; a verse that Bible lacks is left out.</summary>
    public IReadOnlyList<PassageVerse> SecondVerses { get; init; } = [];

    /// <summary>Whether a second translation is shown with the passage.</summary>
    public bool HasSecond => SecondVerses.Count > 0;

    /// <summary>The Bibles of the passage, as the title and the footer name them.</summary>
    public string BibleNames => HasSecond ? $"{BibleName} / {SecondBibleName}" : BibleName;

    public override string Title => $"{Reference} ({BibleNames})";

    /// <summary>A new item with the same passage, second translation included, for another place in a schedule.</summary>
    public BiblePassageItem Copy() => new(Reference, BibleName, Verses) { SecondBibleName = SecondBibleName, SecondVerses = SecondVerses };

    /// <summary>
    /// The passage of <paramref name="reference"/> in <paramref name="bible"/>, and with <paramref name="second"/> the
    /// same verses in that Bible beside it (found by book number, chapter and verse, so book names may differ).
    /// </summary>
    public static BiblePassageItem? Create(Bible.Bible bible, BibleReference reference, Bible.Bible? second = null)
    {
        ArgumentNullException.ThrowIfNull(bible);
        var resolved = BibleReferenceParser.Resolve(bible, reference, out var book);
        if (book is null || resolved.Count == 0)
        {
            return null;
        }

        var verses = resolved.Select(r => new PassageVerse(r.Chapter.Number, r.Verse.Number, reference.TextOf(r.Chapter.Number, r.Verse.Number, r.Verse.Text))).ToArray();
        var normalised = reference with { BookText = book.Name };
        PassageVerse[] secondVerses = [];
        if (second is not null && !ReferenceEquals(second, bible) && second.GetBook(book.Number) is { } secondBook)
        {
            secondVerses = [.. verses
                .Select(v => secondBook.GetChapter(v.Chapter)?.GetVerse(v.Verse) is { } found ? new PassageVerse(v.Chapter, v.Verse, reference.TextOf(v.Chapter, v.Verse, found.Text)) : null)
                .OfType<PassageVerse>()];
        }

        return new BiblePassageItem(normalised.ToString(), bible.Name, verses)
        {
            SecondBibleName = secondVerses.Length > 0 ? second!.Name : string.Empty,
            SecondVerses = secondVerses,
        };
    }

    /// <summary>
    /// Text length in Latin-character widths. CJK characters are about twice as wide and carry far more
    /// meaning each, so they count double; otherwise long Chinese passages never split (Quelea #615).
    /// </summary>
    public static int DisplayLength(string text)
    {
        var length = 0;
        foreach (var c in text)
        {
            // Hangul Jamo, CJK radicals to Yi, Hangul syllables, CJK compatibility, full-width forms.
            int code = c;
            length += code is (>= 0x1100 and <= 0x115F) or (>= 0x2E80 and <= 0xA4CF) or (>= 0xAC00 and <= 0xD7A3)
                or (>= 0xF900 and <= 0xFAFF) or (>= 0xFF00 and <= 0xFF60) ? 2 : 1;
        }

        return length;
    }

    public override IReadOnlyList<Slide> BuildSlides(SlideOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var slides = new List<Slide>();
        var batch = new List<PassageVerse>();
        var second = SecondVerses.ToDictionary(v => (v.Chapter, v.Verse), v => v.Text);
        var chars = 0;
        foreach (var verse in Verses)
        {
            // Beside a second translation each column is half as wide: count both texts.
            var length = DisplayLength(verse.Text) + (second.TryGetValue((verse.Chapter, verse.Verse), out var other) ? DisplayLength(other) : 0);
            var full = batch.Count >= Math.Max(1, options.MaxVersesPerSlide)
                       || (batch.Count > 0 && chars + length > options.MaxCharsPerBibleSlide);
            if (full)
            {
                Flush();
            }

            batch.Add(verse);
            chars += length;
        }

        Flush();
        return slides;

        void Flush()
        {
            if (batch.Count == 0)
            {
                return;
            }

            var multiChapter = Verses[0].Chapter != Verses[^1].Chapter;
            string Number(PassageVerse v) => $"{(multiChapter ? $"{v.Chapter}:" : string.Empty)}{v.Verse}";
            var text = string.Join(' ', batch.Select(v => $"{Number(v)} {v.Text}"));
            var secondText = string.Join(' ', batch.Where(v => second.ContainsKey((v.Chapter, v.Verse))).Select(v => $"{Number(v)} {second[(v.Chapter, v.Verse)]}"));
            var first = batch[0];
            var last = batch[^1];
            var label = first == last ? $"{first.Chapter}:{first.Verse}" : $"{first.Chapter}:{first.Verse}-{(first.Chapter == last.Chapter ? string.Empty : $"{last.Chapter}:")}{last.Verse}";
            slides.Add(new Slide
            {
                Label = label,
                Lines = [text],
                IsProse = true,
                TranslationLines = secondText.Length > 0 ? [secondText] : [],
                SideBySide = secondText.Length > 0,
                FooterLines = [$"{Reference} ({BibleNames})"],
                MinFontSize = options.BibleMinFontSize,
                MaxFontSize = options.BibleMaxFontSize,
            });
            batch.Clear();
            chars = 0;
        }
    }
}
