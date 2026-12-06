using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Cantibeam.App.Services;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Themes;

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

    /// <summary>Translated names for the theme choices shown in lists.</summary>
    public static readonly IValueConverter EnumText = new FuncValueConverter<object?, string>(value => value switch
    {
        BackgroundKind.Color => Loc.T("Colour"),
        BackgroundKind.Image => Loc.T("Picture"),
        BackgroundKind.Video => Loc.T("Video"),
        TextPosition.Default => Loc.T("Default (middle)"),
        TextPosition.TopLeft => Loc.T("Top left"),
        TextPosition.TopCenter => Loc.T("Top centre"),
        TextPosition.TopRight => Loc.T("Top right"),
        TextPosition.MiddleLeft => Loc.T("Middle left"),
        TextPosition.Middle => Loc.T("Middle"),
        TextPosition.MiddleRight => Loc.T("Middle right"),
        TextPosition.BottomLeft => Loc.T("Bottom left"),
        TextPosition.BottomCenter => Loc.T("Bottom centre"),
        TextPosition.BottomRight => Loc.T("Bottom right"),
        TextAlign.Left => Loc.T("Left"),
        TextAlign.Center => Loc.T("Centre"),
        TextAlign.Right => Loc.T("Right"),
        _ => value?.ToString() ?? string.Empty,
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
