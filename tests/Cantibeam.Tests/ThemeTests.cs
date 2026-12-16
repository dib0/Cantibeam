using Cantibeam.Core.Themes;

namespace Cantibeam.Tests;

public class ThemeTests
{
    [Fact]
    public void A_theme_keeps_its_own_transition()
    {
        Assert.Null(QueleaThemeFormat.Parse(QueleaThemeFormat.Format(Theme.Default)).FadeMilliseconds);
        Assert.DoesNotContain("$fade:", QueleaThemeFormat.Format(Theme.Default), StringComparison.Ordinal);
        Assert.Equal(0, QueleaThemeFormat.Parse(QueleaThemeFormat.Format(Theme.Default with { FadeMilliseconds = 0 })).FadeMilliseconds);
        Assert.Equal(800, QueleaThemeFormat.Parse(QueleaThemeFormat.Format(Theme.Default with { FadeMilliseconds = 800 })).FadeMilliseconds);
        Assert.Equal(Theme.MaxFadeMilliseconds, QueleaThemeFormat.Parse("themename:x$fade:99999").FadeMilliseconds);
        Assert.Equal(0, QueleaThemeFormat.Parse("themename:x$fade:-5").FadeMilliseconds);
    }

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

    private static readonly Theme[] ResolverThemes =
    [
        new() { Name = "Song Default" }, new() { Name = "Bible Default" }, new() { Name = "Per Song" },
    ];

    [Theory]
    [InlineData(true, false, "Per Song", "Per Song")]
    [InlineData(false, false, "Per Song", "Song Default")]
    [InlineData(true, false, null, "Song Default")]
    [InlineData(true, true, null, "Bible Default")]
    [InlineData(false, true, "Per Song", "Bible Default")]
    [InlineData(true, false, "Missing", "Song Default")]
    public void Resolver_applies_defaults_and_override_rule(bool itemsOverride, bool isBible, string? itemTheme, string expected)
    {
        var settings = new Cantibeam.Core.Settings.AppSettings
        {
            DefaultThemeName = "Song Default",
            DefaultBibleThemeName = "Bible Default",
            ItemThemesOverrideDefault = itemsOverride,
        };
        Assert.Equal(expected, ThemeResolver.Resolve(ResolverThemes, settings, isBible, itemTheme).Name);
    }

    [Fact]
    public void Resolver_falls_back_to_song_default_and_then_to_item_theme()
    {
        var settings = new Cantibeam.Core.Settings.AppSettings { DefaultThemeName = "Song Default", DefaultBibleThemeName = null };
        Assert.Equal("Song Default", ThemeResolver.Resolve(ResolverThemes, settings, isBiblePassage: true).Name);

        // A default that no longer exists must not hide a theme chosen for the song.
        settings.DefaultThemeName = "Deleted";
        settings.ItemThemesOverrideDefault = false;
        Assert.Equal("Per Song", ThemeResolver.Resolve(ResolverThemes, settings, false, "Per Song").Name);
    }
}
