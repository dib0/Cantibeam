using Cantibeam.Core.Songs;

namespace Cantibeam.Tests;

/// <summary>The CCLI number in what was copied on SongSelect.</summary>
public sealed class SongSelectAddressTests
{
    [Theory]
    [InlineData("https://songselect.ccli.com/songs/22025/amazing-grace", "22025")]
    [InlineData(" https://songselect.ccli.com/Songs/6016351/10000-reasons/viewlyrics?x=1#top\r\n", "6016351")]
    [InlineData("https://songselect.ccli.com/songs/22025", "22025")]
    [InlineData("CCLI Song # 22025", "22025")]
    [InlineData("https://songselect.ccli.com/search/results?search=22025", null)]
    [InlineData("https://songselect.ccli.com/songs/123456789/too-long", null)]
    [InlineData("https://example.com/songs/22025/amazing-grace", null)]
    [InlineData("https://songselect.ccli.com.example.com/songs/22025", null)]
    [InlineData("CCLI License # 123456", null)]
    [InlineData("22025", null)]
    [InlineData("Amazing grace", null)]
    [InlineData(null, null)]
    public void Only_a_song_page_gives_a_number(string? copied, string? expected) => Assert.Equal(expected, SongSelectAddress.Number(copied));
}
