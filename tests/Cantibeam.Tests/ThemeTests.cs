using Cantibeam.Core.Themes;

namespace Cantibeam.Tests;

public class ThemeTests
{
    [Fact]
    public void Parses_quelea_theme_file()
    {
        const string th = "fontname:Noto Sans$translatefontname:System$fontcolour:0xffffffff$translatefontcolour:0xffff80ff$themename:White on Black$isFontBold:false$isFontItalic:false$isTranslateFontBold:false$isTranslateFontItalic:true$backgroundcolour:0x000000ff$shadowcolor:0x999999ff$shadowX:3$shadowY:3$textposition:-1$textalignment:0";
        var theme = QueleaThemeFormat.Parse(th);
        Assert.Equal("White on Black", theme.Name);
        Assert.Equal(ThemeColor.White, theme.FontColor);
        Assert.Equal(new ThemeColor(255, 255, 128), theme.TranslateFontColor);
        Assert.Equal(new ThemeColor(0x99, 0x99, 0x99), theme.Shadow.Color);
        Assert.Equal(TextAlign.Center, theme.Alignment);
        Assert.True(theme.TranslateItalic);
    }

    [Fact]
    public void Round_trips_through_quelea_format()
    {
        var theme = new Theme
        {
            Name = "Odd $name: here", Bold = true, FontColor = new ThemeColor(1, 2, 3, 4),
            BackgroundKind = BackgroundKind.Image, BackgroundPath = "/img/x.png",
            Position = TextPosition.BottomCenter, Alignment = TextAlign.Left,
        };
        var parsed = QueleaThemeFormat.Parse(QueleaThemeFormat.Format(theme));
        Assert.Equal(theme, parsed);
    }

    [Theory]
    [InlineData("java.awt.Color[r=255,g=0,b=10]", 255, 0, 10, 255)]
    [InlineData("#abc", 0xAA, 0xBB, 0xCC, 255)]
    [InlineData("0x11223344", 0x11, 0x22, 0x33, 0x44)]
    public void Parses_colour_formats(string text, int r, int g, int b, int a) =>
        Assert.Equal(new ThemeColor((byte)r, (byte)g, (byte)b, (byte)a), ThemeColor.Parse(text, default));
}
