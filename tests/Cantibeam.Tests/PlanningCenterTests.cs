using System.Net;
using System.Text;
using System.Text.Json;
using Cantibeam.Import.Songs.Formats;

namespace Cantibeam.Tests;

public sealed class PlanningCenterTests
{
    private static readonly string NewLine = Environment.NewLine;

    [Fact]
    public void Chord_charts_become_titled_sections_with_chord_lines()
    {
        var chart = string.Join(NewLine,
            "VERSE 1",
            "[G]Amazing [C]grace (2X)",
            "How sweet the sound",
            "PAGE_BREAK",
            "C",
            "My chains are gone",
            "",
            "Tag along with me");

        var (lyrics, titles) = PlanningCenterFormat.ConvertChart(chart);

        Assert.Equal(["Verse 1", "Chorus"], titles);
        var lines = lyrics.Split('\n');
        Assert.Equal("Verse 1", lines[0]);
        Assert.Equal("G       C", lines[1].TrimEnd());
        Assert.Equal("Amazing grace", lines[2].TrimEnd());
        Assert.DoesNotContain("PAGE_BREAK", lyrics, StringComparison.Ordinal);
        Assert.Contains("Chorus\nMy chains are gone", lyrics, StringComparison.Ordinal);
        // A lyric line that merely starts with a section word stays a lyric line.
        Assert.EndsWith("\n\nTag along with me", lyrics, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reads_every_page_of_songs_with_their_arrangements()
    {
        var server = new FakePlanningCenter();
        var format = new PlanningCenterFormat(() => server);

        var result = await format.ReadAsync(["app", "secret"], null, TestContext.Current.CancellationToken);

        Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("app:secret")), server.Authorization);
        Assert.Equal(["Amazing Grace", "Be Thou My Vision"], result.Songs.Select(s => s.Song.Title));
        var grace = result.Songs[0];
        Assert.Equal("1", grace.SourceId);
        Assert.Equal("John Newton", grace.Song.Author);
        Assert.Equal("22025", grace.Song.Ccli);
        Assert.Equal("G", grace.Song.Key);
        Assert.Equal("V1 C V1", grace.Song.Sequence);
        Assert.StartsWith("Verse 1\nAmazing grace", grace.Song.Lyrics, StringComparison.Ordinal);
        Assert.Contains(result.Warnings, w => w.Contains("Empty Song", StringComparison.Ordinal));
        Assert.True(server.RateLimited);
    }

    [Fact]
    public async Task A_wrong_token_is_reported_as_access_denied()
    {
        var server = new FakePlanningCenter { Reject = true };
        var format = new PlanningCenterFormat(() => server);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            format.ReadAsync(["app", "wrong"], null, TestContext.Current.CancellationToken));
    }

    private sealed class FakePlanningCenter : HttpMessageHandler
    {
        public bool Reject { get; init; }

        public string? Authorization { get; private set; }

        public bool RateLimited { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Authorization = request.Headers.Authorization?.ToString();
            if (Reject)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            }

            var path = request.RequestUri!.PathAndQuery;
            object body;
            if (path.StartsWith("/services/v2/songs?per_page", StringComparison.Ordinal))
            {
                body = new
                {
                    links = new { next = "https://api.planningcenteronline.com/services/v2/songs?offset=2" },
                    data = new object[]
                    {
                        Song("1", "Amazing Grace", "John Newton", 22025),
                        Song("9", "Empty Song", "Nobody", 0),
                    },
                };
            }
            else if (path.StartsWith("/services/v2/songs?offset=2", StringComparison.Ordinal))
            {
                if (!RateLimited)
                {
                    RateLimited = true;
                    var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                    limited.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(1));
                    return Task.FromResult(limited);
                }

                body = new { links = new { }, data = new object[] { Song("2", "Be Thou My Vision", "Irish", 30639) } };
            }
            else if (path.StartsWith("/services/v2/songs/1/arrangements", StringComparison.Ordinal))
            {
                body = Arrangement(string.Join(NewLine, "Verse 1", "Amazing grace how sweet", "", "Chorus", "My chains are gone"), "G", ["Verse 1", "Chorus", "Verse 1"]);
            }
            else if (path.StartsWith("/services/v2/songs/2/arrangements", StringComparison.Ordinal))
            {
                body = Arrangement("Be Thou my vision", "D", []);
            }
            else
            {
                body = new { data = Array.Empty<object>() };
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
            });
        }

        private static object Song(string id, string title, string author, int ccli) =>
            new { id, type = "Song", attributes = new { title, author, ccli_number = ccli, copyright = "Public Domain" } };

        private static object Arrangement(string chart, string key, string[] sequence) =>
            new { data = new object[] { new { id = "a", attributes = new { name = "Default", chord_chart = chart, chord_chart_key = key, sequence } } } };
    }
}
