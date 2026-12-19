using Cantibeam.Core.Schedules;

namespace Cantibeam.Tests;

public class WebItemTests
{
    [Theory]
    [InlineData("church.org/live", "https://church.org/live")]
    [InlineData(" http://x.org ", "http://x.org")]
    [InlineData("rtsp://10.0.0.3/stream", "rtsp://10.0.0.3/stream")]
    [InlineData("file:///C:/secret.txt", null)]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("ftp://x.org/a", null)]
    [InlineData("", null)]
    [InlineData("https://", null)]
    public void Only_addresses_for_a_browser_or_vlc_are_taken(string typed, string? expected) => Assert.Equal(expected, WebItem.Clean(typed));

    [Theory]
    [InlineData("https://x.org/live/index.m3u8?token=1", true)]
    [InlineData("srt://10.0.0.3:9000", true)]
    [InlineData("https://x.org/film.MP4", true)]
    [InlineData("https://x.org/page.html", false)]
    [InlineData("C:\\films\\a.mp4", false)]
    [InlineData(null, false)]
    public void Streams_are_told_from_pages(string? address, bool isStream) => Assert.Equal(isStream, WebItem.IsStream(address));

    [Theory]
    [InlineData("https://www.youtube.com/watch?list=1&v=dQw4w9WgXcQ&t=3", "dQw4w9WgXcQ")]
    [InlineData("https://youtu.be/dQw4w9WgXcQ?si=x", "dQw4w9WgXcQ")]
    [InlineData("https://m.youtube.com/live/dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com/@church", null)]
    [InlineData("https://www.youtube.com/watch?v=%22%3E%3Cscript%3E", null)]
    [InlineData("https://notyoutube.com/watch?v=dQw4w9WgXcQ", null)]
    public void YouTube_videos_are_recognised(string address, string? id) => Assert.Equal(id, WebItem.YouTubeId(address));

    [Fact]
    public void An_item_is_stored_and_shows_as_a_page_or_a_video()
    {
        var page = new WebItem("Site", "https://x.org/");
        Assert.Equal("https://x.org/", Assert.Single(page.BuildSlides(new SlideOptions())).WebAddress);
        Assert.False(page.CanEnd);
        var stream = new WebItem("Live", "https://x.org/a.m3u8");
        Assert.Equal("https://x.org/a.m3u8", Assert.Single(stream.BuildSlides(new SlideOptions())).MediaPath);
        Assert.True(stream.CanEnd);

        var loaded = Assert.IsType<WebItem>(ScheduleItemTypes.Load(ScheduleItemTypes.Save(page, f => f), f => f));
        Assert.Equal((page.Name, page.Address), (loaded.Name, loaded.Address));
        var bad = ScheduleItemTypes.Save(page, f => f);
        bad["address"] = "file:///etc/passwd";
        Assert.Null(ScheduleItemTypes.Load(bad, f => f));
    }
}
