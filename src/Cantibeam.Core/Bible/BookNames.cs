namespace Cantibeam.Core.Bible;

/// <summary>Standard English book names (Protestant canon) and common abbreviations.</summary>
public static class BookNames
{
    private static readonly string[] Names =
    [
        "Genesis", "Exodus", "Leviticus", "Numbers", "Deuteronomy", "Joshua", "Judges", "Ruth",
        "1 Samuel", "2 Samuel", "1 Kings", "2 Kings", "1 Chronicles", "2 Chronicles", "Ezra", "Nehemiah",
        "Esther", "Job", "Psalms", "Proverbs", "Ecclesiastes", "Song of Solomon", "Isaiah", "Jeremiah",
        "Lamentations", "Ezekiel", "Daniel", "Hosea", "Joel", "Amos", "Obadiah", "Jonah", "Micah", "Nahum",
        "Habakkuk", "Zephaniah", "Haggai", "Zechariah", "Malachi", "Matthew", "Mark", "Luke", "John", "Acts",
        "Romans", "1 Corinthians", "2 Corinthians", "Galatians", "Ephesians", "Philippians", "Colossians",
        "1 Thessalonians", "2 Thessalonians", "1 Timothy", "2 Timothy", "Titus", "Philemon", "Hebrews", "James",
        "1 Peter", "2 Peter", "1 John", "2 John", "3 John", "Jude", "Revelation",
    ];

    /// <summary>Extra aliases beyond the automatic prefix matching.</summary>
    internal static readonly Dictionary<string, int> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["psalm"] = 19, ["ps"] = 19, ["song of songs"] = 22, ["songs"] = 22, ["sos"] = 22, ["canticles"] = 22,
        ["jn"] = 43, ["jhn"] = 43, ["mt"] = 40, ["mk"] = 41, ["lk"] = 42, ["rev"] = 66, ["revelations"] = 66,
        ["phil"] = 50, ["phm"] = 57, ["philem"] = 57, ["jud"] = 7, ["jdg"] = 7, ["judg"] = 7, ["ezek"] = 26,
        ["eze"] = 26, ["jas"] = 59,
    };

    public static int Count => Names.Length;

    public static string English(int number) =>
        number >= 1 && number <= Names.Length ? Names[number - 1] : $"Book {number}";
}
