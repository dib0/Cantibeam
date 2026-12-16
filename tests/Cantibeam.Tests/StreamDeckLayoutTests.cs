using Cantibeam.Core.Settings;

namespace Cantibeam.Tests;

/// <summary>What the keys of a Stream Deck used directly by Cantibeam do.</summary>
public sealed class StreamDeckLayoutTests
{
    [Theory]
    [InlineData("next", "next")]
    [InlineData(" section : C ", "section:C")]
    [InlineData("item:3", "item:3")]
    [InlineData("message:Two minutes", "message:Two minutes")]
    [InlineData("item:0", "none")]
    [InlineData("item:x", "none")]
    [InlineData("section:", "none")]
    [InlineData("reboot", "none")]
    [InlineData("", "none")]
    [InlineData(null, "none")]
    [InlineData("black:ignored", "black")]
    public void Stored_keys_are_read_safely(string? stored, string expected) => Assert.Equal(expected, StreamDeckKey.Parse(stored).ToString());

    [Fact]
    public void Item_keys_count_from_one_and_long_texts_are_cut()
    {
        Assert.Equal(2, StreamDeckKey.Parse("item:3").ItemIndex);
        Assert.Null(StreamDeckKey.Parse("next").ItemIndex);
        Assert.Equal(StreamDeckLayout.MaxArgumentLength, StreamDeckKey.Parse("message:" + new string('x', 300)).Argument!.Length);
    }

    [Fact]
    public void The_default_layout_fits_the_model_and_settings_override_it_key_by_key()
    {
        var small = StreamDeckLayout.Default(15);
        Assert.Equal(15, small.Count);
        Assert.Equal(["previous-item", "previous", "next", "next-item", "clear"], small.Take(5).Select(k => k.ToString()));
        Assert.Equal("item:5", small[^1].ToString());
        var xl = StreamDeckLayout.Default(32);
        Assert.Equal(32, xl.Count);
        Assert.Equal("item:16", xl[^1].ToString());
        Assert.Equal("none", xl[14].ToString());
        Assert.Equal(StreamDeckKey.None, StreamDeckLayout.Default(40)[39]);

        var settings = new AppSettings { StreamDeckKeys = ["black", "nonsense"] };
        var keys = StreamDeckLayout.For(settings, 15);
        Assert.Equal(["black", "none", "next"], keys.Take(3).Select(k => k.ToString()));
        Assert.True(StreamDeckLayout.NeedsArgument("item"));
        Assert.False(StreamDeckLayout.NeedsArgument("next"));
    }
}
