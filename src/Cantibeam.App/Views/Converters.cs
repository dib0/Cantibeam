using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Cantibeam.Core.Schedules;

namespace Cantibeam.App.Views;

public static class Converters
{
    public static readonly IValueConverter KindGlyph = new FuncValueConverter<ScheduleItemKind, string>(kind => kind switch
    {
        ScheduleItemKind.Song => "♫",
        ScheduleItemKind.BiblePassage => "✝",
        ScheduleItemKind.Image or ScheduleItemKind.ImageGroup => "▣",
        ScheduleItemKind.Video => "▶",
        _ => "≡",
    });

    /// <summary>Maps a schedule item kind to an icon geometry from Icons.axaml.</summary>
    public static readonly IValueConverter KindIcon = new FuncValueConverter<ScheduleItemKind, Geometry?>(kind =>
    {
        var key = kind switch
        {
            ScheduleItemKind.Song => "Icon.Music",
            ScheduleItemKind.BiblePassage => "Icon.Book",
            ScheduleItemKind.Image or ScheduleItemKind.ImageGroup => "Icon.Image",
            ScheduleItemKind.Video => "Icon.Video",
            ScheduleItemKind.Countdown => "Icon.Timer",
            ScheduleItemKind.Audio => "Icon.Audio",
            ScheduleItemKind.Presentation => "Icon.Presentation",
            _ => "Icon.Announcement",
        };
        object? value = null;
        return Application.Current?.TryGetResource(key, Application.Current.ActualThemeVariant, out value) == true ? value as Geometry : null;
    });
}
