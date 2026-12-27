using System.Text.Json;
using Cantibeam.Ai;
using Cantibeam.Core.Settings;
using Cantibeam.Core.Songs;

namespace Cantibeam.Tests;

/// <summary>Songs of the library that fit a theme, chosen by the AI service.</summary>
public sealed class SongSuggesterTests
{
    [Fact]
    public void A_song_goes_to_the_service_by_its_title_and_first_lines()
    {
        var song = new Song { Title = "Amazing Grace", Lyrics = "Verse 1\nG       C\nAmazing {b}grace{/b}, how sweet the sound\nThat saved a wretch like me\nI once was lost\n\nChorus\nSing" };
        Assert.Equal(new SongCandidate("Amazing Grace", "Amazing grace, how sweet the sound / That saved a wretch like me"), SongSuggester.Candidate(song));
        Assert.Equal(string.Empty, SongSuggester.FirstLines(string.Empty));
        Assert.Equal(120, SongSuggester.FirstLines(new string('x', 300)).Length);

        SongCandidate[] songs = [new("One", "First"), new("Two\nlines", string.Empty), new("Three", "Third")];
        var question = SongSuggester.Question(" Forgiveness\n", " for children ", songs, 1, 2).ReplaceLineEndings("\n");
        Assert.Equal("Theme: Forgiveness\nExtra wishes: for children\n\nSongs:\n1. Two lines\n2. Three | Third\n", question);
        Assert.DoesNotContain("Extra", SongSuggester.Question("Hope", " ", songs, 0, 3), StringComparison.Ordinal);
    }

    [Fact]
    public void Only_songs_of_the_list_come_back()
    {
        var found = SongSuggester.Read(JsonElement.Parse("""
            {"songs": [{"id": 2, "score": 9, "reason": " Sings of grace.\n "}, {"id": "1", "score": "12"}, {"id": 2, "score": 3}, {"id": 4}, {"id": 0}, {"title": "Made up"}, 7, {"id": 3, "score": 2.6, "reason": 5}]}
            """), 10, 3);
        Assert.Equal([new SongSuggestion(11, 9, "Sings of grace."), new SongSuggestion(10, 10, string.Empty), new SongSuggestion(12, 3, string.Empty)], found);
        Assert.Empty(SongSuggester.Read(JsonElement.Parse("{}"), 0, 3));
        Assert.Empty(SongSuggester.Read(JsonElement.Parse("""{"songs": "none"}"""), 0, 3));
        Assert.Equal(5, Assert.Single(SongSuggester.Read(JsonElement.Parse("""{"songs": [{"id": 1, "score": null}]}"""), 0, 1)).Score);
    }

    [Fact]
    public async Task A_large_library_is_asked_about_in_parts_and_the_best_of_all_stay()
    {
        var ct = TestContext.Current.CancellationToken;
        SongCandidate[] songs = [.. Enumerable.Range(1, SongSuggester.BatchSize + 2).Select(i => new SongCandidate($"Song {i}", $"Line {i}"))];
        using var server = new FakeAiServer(
            FakeAiServer.OpenAiText("""{"songs":[{"id":3,"score":6,"reason":"Fits."},{"id":1,"score":8,"reason":"Fits well."}]}"""),
            FakeAiServer.OpenAiText("""Here you go: {"songs":[{"id":2,"score":9,"reason":"Fits best."},{"id":3,"score":10}]}"""));
        var config = new AiConfig(AiProvider.Custom, null, "test", server.OpenAiBase);
        var seen = new List<int>();
        var found = await SongSuggester.SuggestAsync(config, "Grace", "not too slow", songs, "Dutch", 2, new Immediate(seen.Add), ct);

        Assert.Equal([new SongSuggestion(SongSuggester.BatchSize + 1, 9, "Fits best."), new SongSuggestion(0, 8, "Fits well.")], found);
        Assert.Equal([SongSuggester.BatchSize, SongSuggester.BatchSize + 2], seen);
        Assert.Equal(2, server.Requests.Count);
        Assert.Contains("at most 2", server.Requests[0].Body, StringComparison.Ordinal);
        Assert.Contains("written in Dutch", server.Requests[0].Body, StringComparison.Ordinal);
        Assert.Contains($"{SongSuggester.BatchSize}. Song {SongSuggester.BatchSize} | Line {SongSuggester.BatchSize}", server.Requests[0].Body, StringComparison.Ordinal);
        Assert.Contains($"2. Song {SongSuggester.BatchSize + 2}", server.Requests[1].Body, StringComparison.Ordinal);
        Assert.DoesNotContain("3. Song", server.Requests[1].Body, StringComparison.Ordinal);

        // No songs, no question; no theme, no answer.
        Assert.Empty(await SongSuggester.SuggestAsync(config, "Grace", null, [], string.Empty, cancellationToken: ct));
        await Assert.ThrowsAsync<ArgumentException>(() => SongSuggester.SuggestAsync(config, " ", null, songs, "Dutch", cancellationToken: ct));
    }

    private sealed class Immediate(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }
}
