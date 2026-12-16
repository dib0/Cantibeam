namespace Cantibeam.Core.Schedules;

/// <summary>
/// Schedules kept as a starting point ("Standard liturgy", "Youth service"), as schedule files in one folder. A
/// template opens as a new, unsaved schedule, so the template itself is never changed by accident.
/// </summary>
public static class ScheduleTemplates
{
    /// <summary>The longest template name.</summary>
    public const int MaxNameLength = 80;

    /// <summary>The usual order of a Reformed or Protestant service, in English: the app shows it translated.</summary>
    public static IReadOnlyList<string> StandardOrder { get; } =
    [
        CoreText.N("Welcome and announcements"),
        CoreText.N("Votum and greeting"),
        CoreText.N("Song"),
        CoreText.N("Prayer"),
        CoreText.N("Reading of the law"),
        CoreText.N("Song"),
        CoreText.N("Bible reading"),
        CoreText.N("Sermon"),
        CoreText.N("Song"),
        CoreText.N("Prayers"),
        CoreText.N("Collection"),
        CoreText.N("Closing song"),
        CoreText.N("Blessing"),
    ];

    /// <summary>
    /// The standard liturgy: a text slide for each part, named in the language <paramref name="translate"/> gives;
    /// the votum and greeting, the collection and the blessing get their ready-made text.
    /// </summary>
    public static Schedule StandardLiturgy(Func<string, string> translate)
    {
        ArgumentNullException.ThrowIfNull(translate);
        var schedule = new Schedule { IsModified = true };
        foreach (var part in StandardOrder)
        {
            var name = translate(part);
            schedule.Items.Add(new TextItem(name, ReadyTexts.For(part, translate) ?? name));
        }

        return schedule;
    }

    /// <summary>The names of the saved templates, in alphabetical order.</summary>
    public static IReadOnlyList<string> List(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return [];
        }

        return [.. Directory.EnumerateFiles(folder, "*" + ScheduleFile.Extension).Select(Path.GetFileNameWithoutExtension).OfType<string>()
            .Order(StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>
    /// Saves the items of <paramref name="schedule"/>, with their media, as the template <paramref name="name"/>,
    /// replacing a template of that name. The schedule itself keeps its own file. Returns the name used.
    /// </summary>
    public static async Task<string> SaveAsync(Schedule schedule, string name, string folder, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        var clean = CleanName(name) ?? throw new ArgumentException("A template needs a name.", nameof(name));
        Directory.CreateDirectory(folder);
        var copy = new Schedule();
        foreach (var item in schedule.Items)
        {
            copy.Items.Add(item);
        }

        // An existing template with the same name in other capitals is replaced, not doubled.
        var existing = List(folder).FirstOrDefault(n => string.Equals(n, clean, StringComparison.CurrentCultureIgnoreCase));
        if (existing is not null && existing != clean)
        {
            File.Delete(PathOf(folder, existing));
        }

        await ScheduleFile.SaveAsync(copy, PathOf(folder, clean), embedMedia: true, cancellationToken).ConfigureAwait(false);
        return clean;
    }

    /// <summary>A new, unsaved schedule with the items of the template <paramref name="name"/>.</summary>
    public static async Task<Schedule> OpenAsync(string name, string folder, string mediaDirectory, CancellationToken cancellationToken = default)
    {
        var schedule = await ScheduleFile.LoadAsync(PathOf(folder, CleanName(name) ?? name), mediaDirectory, cancellationToken).ConfigureAwait(false);
        schedule.FilePath = null;
        schedule.IsModified = true;
        return schedule;
    }

    /// <summary>Deletes the template <paramref name="name"/>; nothing happens when there is none.</summary>
    public static void Delete(string name, string folder)
    {
        if (CleanName(name) is { } clean && File.Exists(PathOf(folder, clean)))
        {
            File.Delete(PathOf(folder, clean));
        }
    }

    /// <summary>The name as a safe file name: trimmed, without characters a file name cannot hold; null when nothing is left.</summary>
    public static string? CleanName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var invalid = Path.GetInvalidFileNameChars().Concat(['/', '\\', ':', '*', '?', '"', '<', '>', '|']).ToHashSet();
        var clean = new string([.. name.Trim().Select(c => invalid.Contains(c) || char.IsControl(c) ? ' ' : c)]).Trim().Trim('.').Trim();
        if (clean.Length > MaxNameLength)
        {
            clean = clean[..MaxNameLength].Trim();
        }

        return clean.Length == 0 ? null : clean;
    }

    private static string PathOf(string folder, string name) => Path.Combine(folder, name + ScheduleFile.Extension);
}
