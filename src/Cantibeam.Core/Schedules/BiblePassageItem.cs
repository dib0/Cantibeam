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

    public override IReadOnlyList<Slide> BuildSlides(SlideOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var slides = new List<Slide>();
        var batch = new List<PassageVerse>();
        var chars = 0;
        foreach (var verse in Verses)
        {
            var full = batch.Count >= Math.Max(1, options.MaxVersesPerSlide)
                       || (batch.Count > 0 && chars + verse.Text.Length > options.MaxCharsPerBibleSlide);
            if (full)
            {
                Flush();
            }

            batch.Add(verse);
            chars += verse.Text.Length;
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
            slides.Add(new Slide { Label = label, Lines = [text], FooterLines = [$"{Reference} ({BibleName})"] });
            batch.Clear();
            chars = 0;
        }
    }
}
