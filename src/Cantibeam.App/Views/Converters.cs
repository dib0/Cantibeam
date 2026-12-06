using Avalonia.Data.Converters;
using Cantibeam.Core.Schedules;

namespace Cantibeam.App.Views;

public static class Converters
{
    public static readonly IValueConverter KindGlyph = new FuncValueConverter<ScheduleItemKind, string>(kind => kind switch
    {
        ScheduleItemKind.Song => "♫",
        ScheduleItemKind.BiblePassage => "✝",
        ScheduleItemKind.Image => "▣",
        ScheduleItemKind.Video => "▶",
        _ => "≡",
    });
}
