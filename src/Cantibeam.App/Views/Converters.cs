using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Cantibeam.App.Services;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Themes;

namespace Cantibeam.App.Views;

public static class Converters
{
    public static readonly IValueConverter KindGlyph = new FuncValueConverter<ScheduleItemKind, string>(kind => ScheduleItemTypes.Of(kind).Glyph);

    /// <summary>Translated names for the theme choices shown in lists.</summary>
    public static readonly IValueConverter EnumText = new FuncValueConverter<object?, string>(value => value switch
    {
        BackgroundKind.Color => Loc.T("Colour"),
        BackgroundKind.Image => Loc.T("Picture"),
        BackgroundKind.Video => Loc.T("Video"),
        BackgroundKind.Camera => Loc.T("Camera or capture card"),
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
    /// <summary>Red for errors, amber for warnings, from the app's own brushes.</summary>
    public static readonly IValueConverter CheckLevelBrush = new FuncValueConverter<CheckLevel, IBrush?>(level =>
    {
        object? value = null;
        var key = level == CheckLevel.Error ? "LiveBrush" : "WarningBrush";
        return Application.Current?.TryGetResource(key, Application.Current.ActualThemeVariant, out value) == true ? value as IBrush : null;
    });

    // Small pictures already made for the media list, by path; emptied when it grows large.
    private static readonly Dictionary<string, Avalonia.Media.Imaging.Bitmap?> Thumbnails = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A small picture of a picture file in the media list; null for other files or a picture that cannot be read.</summary>
    public static readonly IValueConverter MediaThumbnail = new FuncValueConverter<ViewModels.MediaFile?, Avalonia.Media.Imaging.Bitmap?>(file =>
    {
        if (file is not { IsPicture: true })
        {
            return null;
        }

        if (Thumbnails.TryGetValue(file.Path, out var cached))
        {
            return cached;
        }

        if (Thumbnails.Count > 500)
        {
            Thumbnails.Clear();
        }

        Avalonia.Media.Imaging.Bitmap? bitmap = null;
        try
        {
            using var stream = File.OpenRead(file.Path);
            bitmap = Avalonia.Media.Imaging.Bitmap.DecodeToWidth(stream, 96);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            // Not a picture Avalonia can read: the list shows the icon.
        }

        Thumbnails[file.Path] = bitmap;
        return bitmap;
    });

    public static readonly IValueConverter KindIcon = new FuncValueConverter<ScheduleItemKind, Geometry?>(kind =>
    {
        object? value = null;
        return Application.Current?.TryGetResource(ScheduleItemTypes.Of(kind).Icon, Application.Current.ActualThemeVariant, out value) == true ? value as Geometry : null;
    });
}
