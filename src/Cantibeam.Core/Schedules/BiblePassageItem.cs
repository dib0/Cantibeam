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

    public override string Title => $"{Reference} ({BibleName})";

    public static BiblePassageItem? Create(Bible.Bible bible, BibleReference reference)
    {
        ArgumentNullException.ThrowIfNull(bible);
        var resolved = BibleReferenceParser.Resolve(bible, reference, out var book);
        if (book is null || resolved.Count == 0)
        {
            return null;
        }

        var verses = resolved.Select(r => new PassageVerse(r.Chapter.Number, r.Verse.Number, r.Verse.Text)).ToArray();
        var normalised = reference with { BookText = book.Name };
        return new BiblePassageItem(normalised.ToString(), bible.Name, verses);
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
        var chars = 0;
        foreach (var verse in Verses)
        {
            var full = batch.Count >= Math.Max(1, options.MaxVersesPerSlide)
                       || (batch.Count > 0 && chars + DisplayLength(verse.Text) > options.MaxCharsPerBibleSlide);
            if (full)
            {
                Flush();
            }

            batch.Add(verse);
            chars += DisplayLength(verse.Text);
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
            var text = string.Join(' ', batch.Select(v => $"{(multiChapter ? $"{v.Chapter}:" : string.Empty)}{v.Verse} {v.Text}"));
            var first = batch[0];
            var last = batch[^1];
            var label = first == last ? $"{first.Chapter}:{first.Verse}" : $"{first.Chapter}:{first.Verse}-{(first.Chapter == last.Chapter ? string.Empty : $"{last.Chapter}:")}{last.Verse}";
            slides.Add(new Slide { Label = label, Lines = [text], IsProse = true, FooterLines = [$"{Reference} ({BibleName})"] });
            batch.Clear();
            chars = 0;
        }
    }
}
