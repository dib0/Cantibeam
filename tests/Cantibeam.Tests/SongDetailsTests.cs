using System.Text.Json;
using Cantibeam.Ai;
using Cantibeam.Core.Songs;

namespace Cantibeam.Tests;

/// <summary>Completing the author, CCLI number and other details of songs.</summary>
public sealed class SongDetailsTests
{
    [Theory]
    [InlineData(SongDetail.Ccli, "#22025", "22025")]
    [InlineData(SongDetail.Ccli, "unknown", null)]
    [InlineData(SongDetail.Ccli, "123456789", null)]
    [InlineData(SongDetail.Year, "1779", "1779")]
    [InlineData(SongDetail.Year, "3050", null)]
    [InlineData(SongDetail.Author, " John\n Newton ", "John Newton")]
    [InlineData(SongDetail.Author, " ", null)]
    public void Only_values_that_can_be_right_are_taken(SongDetail detail, string value, string? expected) =>
        Assert.Equal(expected, SongDetails.Clean(detail, value));

    [Fact]
    public void What_a_song_has_is_never_replaced()
    {
        var song = new Song { Author = "Newton" };
        Assert.False(SongDetails.Fill(song, SongDetail.Author, "Someone else"));
        foreach (var detail in SongDetails.All.Skip(1))
        {
            Assert.True(SongDetails.Fill(song, detail, "1779"));
        }

        Assert.Equal(("Newton", "1779", "1779", "1779", "1779"), (song.Author, song.Ccli, song.Copyright, song.Year, song.Publisher));
    }

    [Fact]
    public void Copies_in_the_library_help_each_other_when_they_agree()
    {
        const string Lyrics = "Amazing grace how sweet the sound that saved a wretch like me";
        var found = SongDetails.FromCopies(
        [
            new Song { Title = "A", Lyrics = Lyrics, Author = "John Newton", Ccli = "22025" },
            new Song { Title = "B", Lyrics = Lyrics, Ccli = "4755360" },
            new Song { Title = "C", Lyrics = Lyrics },
            new Song { Title = "D", Lyrics = "Something else entirely" },
        ], TestContext.Current.CancellationToken);
        Assert.Equal(["B", "C"], found.Select(f => f.Song.Title).Order(StringComparer.Ordinal));
        Assert.All(found, f => Assert.Equal((SongDetail.Author, "John Newton"), (f.Detail, f.Value))); // Not which number is right.

        // The translation of a song has its number, but a translator and copyright of its own.
        Assert.Empty(SongDetails.FromCopies(
        [
            new Song { Title = "A", Lyrics = Lyrics, Ccli = "22025", Copyright = "Public Domain" },
            new Song { Title = "B", Lyrics = "Genade zo oneindig groot dat ik die het niet verdien", Ccli = "22025" },
        ], TestContext.Current.CancellationToken));
    }

    [Fact]
    public void The_question_has_what_is_known_and_the_answer_only_fills_what_was_asked()
    {
        Song[] songs =
        [
            new() { Title = "Amazing Grace", Author = "John Newton", Lyrics = "Verse 1\n{softly}\nOne\nTwo\nThree\nFour\nFive" },
            new() { Title = "Unknown" },
        ];
        SongDetail[] wanted = [SongDetail.Author, SongDetail.Ccli];
        var question = JsonElement.Parse(SongDetailFinder.Question(songs, wanted)).GetProperty("songs")[0];
        Assert.Equal(["One", "Two", "Three", "Four"], question.GetProperty("lines").EnumerateArray().Select(l => l.GetString()));
        Assert.Equal("John Newton", question.GetProperty("known").GetProperty("author").GetString());
        Assert.Equal("ccli", Assert.Single(question.GetProperty("wanted").EnumerateArray()).GetString());

        var found = SongDetailFinder.Read(JsonElement.Parse("""
            {"songs": [{"id": 1, "author": "Wrong", "ccli": 22025, "year": "1779"}, {"id": "2", "author": "", "ccli": "not known"}, {"id": 1, "ccli": "1111"}, {"id": 9, "ccli": "2222"}, 5]}
            """), songs, wanted);
        Assert.Equal(new FoundDetail(songs[0], SongDetail.Ccli, "22025"), Assert.Single(found));
        Assert.Empty(SongDetailFinder.Read(JsonElement.Parse("{}"), songs, wanted));
    }
}
