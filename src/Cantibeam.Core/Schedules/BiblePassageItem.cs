using Cantibeam.Core.Bible;

namespace Cantibeam.Core.Schedules;

public sealed record PassageVerse(int Chapter, int Verse, string Text);

/// <summary>The verses of a passage in a third or fourth Bible.</summary>
public sealed record PassageTranslation(string BibleName, IReadOnlyList<PassageVerse> Verses);

/// <summary>A Bible passage. Verses are copied in so the schedule works without the Bible file.</summary>
public sealed class BiblePassageItem(string reference, string bibleName, IReadOnlyList<PassageVerse> verses) : ScheduleItem
{
    public string Reference { get; } = reference;
    public string BibleName { get; } = bibleName;
    public IReadOnlyList<PassageVerse> Verses { get; private set; } = verses;

    public override ScheduleItemKind Kind => ScheduleItemKind.BiblePassage;

    /// <summary>A second translation shown beside the first; empty for none.</summary>
    public string SecondBibleName { get; set; } = string.Empty;

    /// <summary>The same verses in <see cref="SecondBibleName"/>; a verse that Bible lacks is left out.</summary>
    public IReadOnlyList<PassageVerse> SecondVerses { get; set; } = [];

    /// <summary>The most Bibles one passage can show.</summary>
    public const int MaxBibles = 4;

    /// <summary>The same verses in a third and fourth Bible.</summary>
    public IReadOnlyList<PassageTranslation> More { get; set; } = [];

    /// <summary>The copyright lines of online Bibles, which must be shown with the text.</summary>
    public string Copyright { get; set; } = string.Empty;

    /// <summary>When text of an online Bible was fetched; null when all of it came from files.</summary>
    public DateOnly? FetchedOn { get; set; }

    /// <summary>Whether text of an online Bible is too old to be used: it has to be fetched again.</summary>
    public bool IsExpired(DateOnly today) => FetchedOn is { } fetched && today.DayNumber - fetched.DayNumber >= Bible.ApiBibleClient.KeepDays;

    /// <summary>Takes over the text of <paramref name="fresh"/>, the same passage fetched again.</summary>
    public void Refresh(BiblePassageItem fresh)
    {
        ArgumentNullException.ThrowIfNull(fresh);
        (Verses, SecondBibleName, SecondVerses, More, Copyright, FetchedOn) = (fresh.Verses, fresh.SecondBibleName, fresh.SecondVerses, fresh.More, fresh.Copyright, fresh.FetchedOn);
    }

    /// <summary>Whether a second translation is shown with the passage.</summary>
    public bool HasSecond => SecondVerses.Count > 0;

    /// <summary>The Bibles of the passage, as the title and the footer name them.</summary>
    public string BibleNames => string.Join(" / ", AllBibles);

    /// <summary>The names of the Bibles, in the order they are shown.</summary>
    public IReadOnlyList<string> AllBibles => [BibleName, .. HasSecond ? [SecondBibleName] : Array.Empty<string>(), .. More.Select(m => m.BibleName)];

    public override string Title => $"{Reference} ({BibleNames})";

    /// <summary>A new item with the same passage, second translation included, for another place in a schedule.</summary>
    public BiblePassageItem Copy() => new(Reference, BibleName, Verses) { SecondBibleName = SecondBibleName, SecondVerses = SecondVerses, More = More, Copyright = Copyright, FetchedOn = FetchedOn };

    /// <summary>
    /// The passage of <paramref name="reference"/> in <paramref name="bible"/>, and with <paramref name="others"/> the
    /// same verses in up to three more Bibles beside it (found by book number, chapter and verse, so book names may differ).
    /// </summary>
    public static BiblePassageItem? Create(Bible.Bible bible, BibleReference reference, params IReadOnlyList<Bible.Bible?> others)
    {
        ArgumentNullException.ThrowIfNull(bible);
        var resolved = BibleReferenceParser.Resolve(bible, reference, out var book);
        if (book is null || resolved.Count == 0)
        {
            return null;
        }

        var verses = resolved.Select(r => new PassageVerse(r.Chapter.Number, r.Verse.Number, reference.TextOf(r.Chapter.Number, r.Verse.Number, r.Verse.Text))).ToArray();
        var normalised = reference with { BookText = book.Name };
        var used = new List<Bible.Bible> { bible };
        var found = new List<PassageTranslation>();
        foreach (var other in others)
        {
            if (other is null || used.Contains(other) || used.Count >= MaxBibles || other.GetBook(book.Number) is not { } otherBook)
            {
                continue;
            }

            PassageVerse[] same = [.. verses
                .Select(v => otherBook.GetChapter(v.Chapter)?.GetVerse(v.Verse) is { } verse ? new PassageVerse(v.Chapter, v.Verse, reference.TextOf(v.Chapter, v.Verse, verse.Text)) : null)
                .OfType<PassageVerse>()];
            if (same.Length > 0)
            {
                used.Add(other);
                found.Add(new PassageTranslation(other.Name, same));
            }
        }

        return new BiblePassageItem(normalised.ToString(), bible.Name, verses)
        {
            SecondBibleName = found.Count > 0 ? found[0].BibleName : string.Empty,
            SecondVerses = found.Count > 0 ? found[0].Verses : [],
            More = [.. found.Skip(1)],
            Copyright = string.Join("  ", used.Where(b => b.Online is not null && b.Copyright.Length > 0).Select(b => b.Copyright.Length > 200 ? b.Copyright[..199] + "…" : b.Copyright).Distinct()),
            FetchedOn = used.Any(b => b.Online is not null) ? DateOnly.FromDateTime(DateTime.Now) : null,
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
        var others = new[] { SecondVerses }.Concat(More.Select(m => m.Verses)).Where(v => v.Count > 0)
            .Select(verses => verses.DistinctBy(v => (v.Chapter, v.Verse)).ToDictionary(v => (v.Chapter, v.Verse), v => v.Text)).ToArray();
        var chars = 0;
        foreach (var verse in Verses)
        {
            // Beside other translations each column is narrower: count all texts.
            var length = DisplayLength(verse.Text) + others.Sum(o => o.TryGetValue((verse.Chapter, verse.Verse), out var other) ? DisplayLength(other) : 0);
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
            string[] columns = [.. others.Select(o => string.Join(' ', batch.Where(v => o.ContainsKey((v.Chapter, v.Verse))).Select(v => $"{Number(v)} {o[(v.Chapter, v.Verse)]}"))).Where(t => t.Length > 0)];
            var first = batch[0];
            var last = batch[^1];
            var label = first == last ? $"{first.Chapter}:{first.Verse}" : $"{first.Chapter}:{first.Verse}-{(first.Chapter == last.Chapter ? string.Empty : $"{last.Chapter}:")}{last.Verse}";
            slides.Add(new Slide
            {
                Label = label,
                Lines = [text],
                IsProse = true,
                TranslationLines = [.. columns.Take(1)],
                MoreColumns = [.. columns.Skip(1)],
                SideBySide = columns.Length > 0,
                FooterLines = Copyright.Length > 0 ? [$"{Reference} ({BibleNames})", Copyright] : [$"{Reference} ({BibleNames})"],
                MinFontSize = options.BibleMinFontSize,
                MaxFontSize = options.BibleMaxFontSize,
            });
            batch.Clear();
            chars = 0;
        }
    }
}
