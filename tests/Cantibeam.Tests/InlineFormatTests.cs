using Cantibeam.Core.Lyrics;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Themes;

namespace Cantibeam.Tests;

public sealed class InlineFormatTests
{
    [Fact]
    public void Tags_are_taken_out_and_their_parts_kept()
    {
        var (plain, spans, map) = InlineFormat.Parse("A {b}bold {i}and{/i}{/b} {COLOR:Red}red{/color}, {color:#00F}blue");
        Assert.Equal("A bold and red, blue", plain);
        Assert.Equal(
        [
            new FormatSpan(2, 5, true, false, false, null),
            new FormatSpan(7, 3, true, true, false, null),
            new FormatSpan(11, 3, false, false, false, new ThemeColor(230, 40, 40)),
            new FormatSpan(16, 4, false, false, false, new ThemeColor(0, 0, 255)),
        ], spans);
        Assert.Equal(2, map[2]); // where {b} stood
        Assert.Equal(2, map[5]); // the "b" after it
        Assert.Equal(plain.Length, map[^1]);

        // Nested colours return to the outer one; underline runs on over the line break until it is closed.
        var nested = InlineFormat.Parse("{color:red}a{color:blue}b{/color}c{/color}{u}x\ny");
        Assert.Equal("abcx\ny", nested.Plain);
        Assert.Equal([new ThemeColor(230, 40, 40), new ThemeColor(60, 130, 240), new ThemeColor(230, 40, 40)], nested.Spans.Take(3).Select(s => s.Color!.Value));
        Assert.Equal(new FormatSpan(3, 3, false, false, true, null), nested.Spans[^1]);

        // Not formatting: fields, unknown names, bad colours, a brace that is never closed, a stray closing tag.
        Assert.Equal("{clock} {red}x{/red} {color:nope} {color:#12345} {b", InlineFormat.Strip("{clock} {red}x{/red} {color:nope} {color:#12345} {b"));
        Assert.Equal("text", InlineFormat.Strip("{/b}text{/i}{/color}"));
        Assert.Empty(InlineFormat.Parse("{/b}text").Spans);
        Assert.Equal("{" + new string('x', 30) + "}", InlineFormat.Strip("{" + new string('x', 30) + "}"));
        Assert.Equal("plain", InlineFormat.Strip("plain"));
        Assert.True(InlineFormat.HasTags("{i}x{/i}"));
        Assert.False(InlineFormat.HasTags("{clock}"));
        Assert.False(InlineFormat.HasTags("none"));
        Assert.Contains("purple", InlineFormat.ColorNames);
    }

    [Fact]
    public void Wrap_puts_tags_around_the_selection()
    {
        Assert.Equal(("say {b}hello{/b} world", 7, 12), InlineFormat.Wrap("say hello world", 4, 9, "{b}", "{/b}"));
        Assert.Equal(("say {b}hello{/b} world", 7, 12), InlineFormat.Wrap("say hello world", 9, 4, "{b}", "{/b}"));
        Assert.Equal(("ab{i}{/i}", 5, 5), InlineFormat.Wrap("ab", 7, 7, "{i}", "{/i}"));
        Assert.Equal(("{u}{/u}", 3, 3), InlineFormat.Wrap(null, 0, 0, "{u}", "{/u}"));
    }

    [Fact]
    public void Lists_song_sheets_and_screen_readers_get_the_text_without_tags()
    {
        var slide = new Slide { Label = "Verse 1", Lines = ["{b}Amazing{/b} grace", "how {color:red}sweet{/color}"] };
        Assert.Equal("Amazing grace" + Environment.NewLine + "how sweet", slide.PreviewText);
        Assert.Equal("Verse 1: Amazing grace / how sweet", slide.ToString());

        var sheet = SongSheet.Create(new Core.Songs.Song { Title = "Grace", Lyrics = "Verse 1\n{b}Amazing{/b} grace" }, includeChords: false);
        Assert.Equal("Amazing grace", sheet.Sections[0].Lines[0].Lyrics);
    }
}
