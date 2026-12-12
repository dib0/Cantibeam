using Cantibeam.Core.Settings;

namespace Cantibeam.Tests;

public sealed class LyricsPageLookTests
{
    [Fact]
    public void Defaults_give_the_dark_page_with_the_devices_own_font()
    {
        var css = LyricsPageLook.Css(new AppSettings());
        Assert.Contains("color-scheme: dark;", css, StringComparison.Ordinal);
        Assert.Contains("--lyrics-bg: #101318;", css, StringComparison.Ordinal);
        Assert.Contains("--lyrics-text: #EEF1F5;", css, StringComparison.Ordinal);
        Assert.Contains("--lyrics-font: system-ui,", css, StringComparison.Ordinal);
        Assert.Contains("--lyrics-size: 1;", css, StringComparison.Ordinal);
    }

    [Fact]
    public void Chosen_font_size_and_colours_are_used()
    {
        var css = LyricsPageLook.Css(new AppSettings
        {
            LyricsPageFont = "Georgia",
            LyricsPageTextSize = 150,
            LyricsPageTextColor = "#000",
            LyricsPageBackgroundColor = "#fffff0",
        });
        Assert.Contains("color-scheme: light;", css, StringComparison.Ordinal);
        Assert.Contains("--lyrics-bg: #FFFFF0;", css, StringComparison.Ordinal);
        Assert.Contains("--lyrics-text: #000000;", css, StringComparison.Ordinal);
        Assert.Contains("--lyrics-font: \"Georgia\", system-ui", css, StringComparison.Ordinal);
        Assert.Contains("--lyrics-size: 1.5;", css, StringComparison.Ordinal);

        // A generic font kind is written without quotes; sizes are kept within bounds.
        Assert.Contains("--lyrics-font: serif;", LyricsPageLook.Css(new AppSettings { LyricsPageFont = "Serif" }), StringComparison.Ordinal);
        Assert.Contains("--lyrics-size: 3;", LyricsPageLook.Css(new AppSettings { LyricsPageTextSize = 9000 }), StringComparison.Ordinal);
        Assert.Contains("--lyrics-size: 0.5;", LyricsPageLook.Css(new AppSettings { LyricsPageTextSize = 1 }), StringComparison.Ordinal);
    }

    [Fact]
    public void Settings_cannot_add_other_css()
    {
        var css = LyricsPageLook.Css(new AppSettings
        {
            LyricsPageFont = "Arial\"; } body { display: none; } /*",
            LyricsPageTextColor = "red; background: url(https://evil.example)",
            LyricsPageBackgroundColor = "#12345",
        });
        Assert.Contains("--lyrics-font: \"Arial body display none\"", css, StringComparison.Ordinal);
        Assert.Contains("--lyrics-text: #EEF1F5;", css, StringComparison.Ordinal);
        Assert.Contains("--lyrics-bg: #101318;", css, StringComparison.Ordinal);
        Assert.DoesNotContain("evil", css, StringComparison.Ordinal);
        Assert.Single(css, c => c == '}');
    }

    [Theory]
    [InlineData("#abc", "#AABBCC")]
    [InlineData(" #A1b2C3 ", "#A1B2C3")]
    [InlineData("abc", null)]
    [InlineData("#ggg", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Colours_are_read_as_hex(string? value, string? expected) => Assert.Equal(expected, LyricsPageLook.NormaliseColor(value));

    [Fact]
    public void Font_names_keep_only_safe_characters()
    {
        Assert.Null(LyricsPageLook.NormaliseFont("  "));
        Assert.Null(LyricsPageLook.NormaliseFont("\";{}"));
        Assert.Equal("Noto Sans", LyricsPageLook.NormaliseFont(" Noto   Sans "));
        Assert.Equal(64, LyricsPageLook.NormaliseFont(new string('a', 100))!.Length);
        Assert.True(LyricsPageLook.IsLight("#FFFFFF"));
        Assert.False(LyricsPageLook.IsLight("nonsense"));
    }

    [Fact]
    public void Page_options_show_everything_by_default_and_carry_the_idle_text_as_plain_json()
    {
        using var defaults = System.Text.Json.JsonDocument.Parse(LyricsPageLook.PageJson(new AppSettings()));
        Assert.True(defaults.RootElement.GetProperty("title").GetBoolean());
        Assert.True(defaults.RootElement.GetProperty("chords").GetBoolean());
        Assert.Equal(string.Empty, defaults.RootElement.GetProperty("idle").GetString());

        var json = LyricsPageLook.PageJson(new AppSettings
        {
            LyricsPageShowTitle = false,
            LyricsPageShowChords = false,
            LyricsPageIdleText = "  Welcome <b>\"all\"</b>\r\nCoffee after  ",
        });
        Assert.DoesNotContain("<b>", json, StringComparison.Ordinal);
        using var chosen = System.Text.Json.JsonDocument.Parse(json);
        Assert.False(chosen.RootElement.GetProperty("title").GetBoolean());
        Assert.False(chosen.RootElement.GetProperty("chords").GetBoolean());
        Assert.Equal("Welcome <b>\"all\"</b>\nCoffee after", chosen.RootElement.GetProperty("idle").GetString());

        using var longText = System.Text.Json.JsonDocument.Parse(LyricsPageLook.PageJson(new AppSettings { LyricsPageIdleText = new string('a', 5000) }));
        Assert.Equal(LyricsPageLook.MaxIdleTextLength, longText.RootElement.GetProperty("idle").GetString()!.Length);
    }
}
