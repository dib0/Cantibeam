namespace Cantibeam.Core.Bible;

public sealed record BibleVerse(int Number, string Text);

public sealed class BibleChapter(int number, IReadOnlyList<BibleVerse> verses)
{
    public int Number { get; } = number;
    public IReadOnlyList<BibleVerse> Verses { get; } = verses;

    public BibleVerse? GetVerse(int number)
    {
        // Verses are nearly always contiguous from 1, so try the direct index first.
        if (number >= 1 && number <= Verses.Count && Verses[number - 1].Number == number)
        {
            return Verses[number - 1];
        }

        return Verses.FirstOrDefault(v => v.Number == number);
    }
}

public sealed class BibleBook(int number, string name, string shortName, IReadOnlyList<BibleChapter> chapters)
{
    public int Number { get; } = number;
    public string Name { get; } = name;
    public string ShortName { get; } = shortName;
    public IReadOnlyList<BibleChapter> Chapters { get; } = chapters;

    public BibleChapter? GetChapter(int number) =>
        number >= 1 && number <= Chapters.Count && Chapters[number - 1].Number == number
            ? Chapters[number - 1]
            : Chapters.FirstOrDefault(c => c.Number == number);

    public override string ToString() => Name;
}

public sealed class Bible(string name, string filePath, IReadOnlyList<BibleBook> books)
{
    public string Name { get; } = name;
    public string FilePath { get; } = filePath;
    public IReadOnlyList<BibleBook> Books { get; } = books;

    /// <summary>Where the text comes from when it is not on this computer; null for a Bible file.</summary>
    public OnlineBibleText? Online { get; init; }

    /// <summary>The line that must be shown with the text; empty for none.</summary>
    public string Copyright { get; set; } = string.Empty;

    public BibleBook? GetBook(int number) => Books.FirstOrDefault(b => b.Number == number);

    public override string ToString() => Name;
}
