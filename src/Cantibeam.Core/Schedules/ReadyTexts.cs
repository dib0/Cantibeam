namespace Cantibeam.Core.Schedules;

/// <summary>A ready-made announcement: a name for the schedule and the lines of its slides.</summary>
public sealed record ReadyText(string Name, string Text);

/// <summary>
/// Ready-made announcements for the fixed parts of a service: the votum and greeting, the collection and the
/// blessing. Every line is translated on its own; an empty line starts a new slide. The Bible words are in
/// public-domain wording (King James Version in English) or the usual liturgical form.
/// </summary>
public static class ReadyTexts
{
    private static readonly (string Name, string[] Lines)[] Texts =
    [
        (CoreText.N("Votum and greeting"),
        [
            CoreText.N("Our help is in the name of the LORD, who made heaven and earth."),
            CoreText.N("Psalm 124:8"),
            string.Empty,
            CoreText.N("Grace to you and peace from God our Father, and the Lord Jesus Christ."),
            CoreText.N("Romans 1:7"),
        ]),
        (CoreText.N("Collection"),
        [
            CoreText.N("Collection"),
            CoreText.N("Thank you for your gift."),
        ]),
        (CoreText.N("Blessing"),
        [
            CoreText.N("The LORD bless thee, and keep thee:"),
            CoreText.N("The LORD make his face shine upon thee, and be gracious unto thee:"),
            CoreText.N("The LORD lift up his countenance upon thee, and give thee peace."),
            CoreText.N("Numbers 6:24-26"),
        ]),
    ];

    /// <summary>The ready-made texts in the language <paramref name="translate"/> gives.</summary>
    public static IReadOnlyList<ReadyText> All(Func<string, string> translate)
    {
        ArgumentNullException.ThrowIfNull(translate);
        return [.. Texts.Select(t => new ReadyText(translate(t.Name), string.Join('\n', t.Lines.Select(l => l.Length == 0 ? l : translate(l)))))];
    }

    /// <summary>The ready-made text for a part of the service by its English name, translated; null when there is none.</summary>
    public static string? For(string englishName, Func<string, string> translate)
    {
        ArgumentNullException.ThrowIfNull(translate);
        var index = Array.FindIndex(Texts, t => t.Name == englishName);
        return index < 0 ? null : All(translate)[index].Text;
    }
}
