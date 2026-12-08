using System.Globalization;
using Avalonia.Media;
using Cantibeam.App.Views;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Themes;

namespace Cantibeam.App.Tests.Views;

public sealed class ConvertersTests
{
    private static object? Convert(Avalonia.Data.Converters.IValueConverter converter, object? value) =>
        converter.Convert(value, typeof(object), null, CultureInfo.InvariantCulture);

    [Theory]
    [InlineData(ScheduleItemKind.Song, "♫")]
    [InlineData(ScheduleItemKind.BiblePassage, "✝")]
    [InlineData(ScheduleItemKind.Image, "▣")]
    [InlineData(ScheduleItemKind.ImageGroup, "▣")]
    [InlineData(ScheduleItemKind.Video, "▶")]
    [InlineData(ScheduleItemKind.Text, "≡")]
    public void Each_kind_has_a_glyph(ScheduleItemKind kind, string glyph) => Assert.Equal(glyph, Convert(Converters.KindGlyph, kind));

    [Fact]
    public void Theme_choices_have_readable_names()
    {
        Assert.Equal("Colour", Convert(Converters.EnumText, BackgroundKind.Color));
        Assert.Equal("Picture", Convert(Converters.EnumText, BackgroundKind.Image));
        Assert.Equal("Video", Convert(Converters.EnumText, BackgroundKind.Video));
        Assert.Equal("Centre", Convert(Converters.EnumText, TextAlign.Center));
        Assert.Equal("Left", Convert(Converters.EnumText, TextAlign.Left));
        Assert.Equal("Right", Convert(Converters.EnumText, TextAlign.Right));
        Assert.Equal("other", Convert(Converters.EnumText, "other"));
        Assert.Equal(string.Empty, Convert(Converters.EnumText, null));
        var positions = Enum.GetValues<TextPosition>().Select(p => (string)Convert(Converters.EnumText, p)!).ToList();
        Assert.Equal(["Top left", "Top centre", "Top right", "Middle left", "Middle", "Middle right", "Bottom left", "Bottom centre", "Bottom right", "Default (middle)"], positions);
    }

    [Fact]
    public Task Each_kind_has_an_icon_from_the_app_resources() => UI.Run(() =>
    {
        var icons = Enum.GetValues<ScheduleItemKind>().Select(k => Convert(Converters.KindIcon, k)).ToList();
        Assert.All(icons, icon => Assert.IsAssignableFrom<Geometry>(icon));
        Assert.NotSame(icons[0], icons[1]);
    });
}
