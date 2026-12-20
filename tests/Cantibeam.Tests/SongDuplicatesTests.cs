using Cantibeam.Core.Songs;
using Cantibeam.Core.Storage;

namespace Cantibeam.Tests;

/// <summary>Songs that are in the library more than once.</summary>
public sealed class SongDuplicatesTests
{
    private const string Grace = "Verse 1\nAmazing grace, how sweet the sound\nThat saved a wretch like me\nI once was lost but now am found\nWas blind but now I see";

    private static Song Make(string title, string lyrics = "", string ccli = "", string author = "") => new() { Title = title, Lyrics = lyrics, Ccli = ccli, Author = author };

    private static IReadOnlyList<DuplicateSongs> Find(IReadOnlyList<Song> songs) => SongDuplicates.Find(songs, TestContext.Current.CancellationToken);

    private static List<string[]> Titles(params Song[] songs) => [.. Find(songs).Select(g => g.Songs.Select(s => s.Title).Order(StringComparer.Ordinal).ToArray())];

    [Fact]
    public void Case_punctuation_chords_and_comments_do_not_make_another_song()
    {
        var group = Assert.Single(Find(
        [
            Make("Amazing Grace", Grace),
            Make("Genade", "[Verse]\nG  C  G\nAMAZING GRACE how {softly} sweet the sound!\nthat saved a {b}wretch{/b} like me;\nI once was lost, but now am found\nwas blind, but now I see.", author: "John Newton"),
            Make("Psalm 23", "The Lord is my shepherd I shall not want\nHe makes me lie down in green pastures"),
        ]));
        Assert.Equal(DuplicateReason.SameLyrics, group.Reason);
        Assert.Equal(["Genade", "Amazing Grace"], group.Songs.Select(s => s.Title)); // The one with an author is more complete.
    }

    [Fact]
    public void Nearly_the_same_lyrics_or_the_same_number_are_found()
    {
        var similar = Assert.Single(Find([Make("A", Grace), Make("B", Grace + "\n\nVerse 2\nTwas grace that taught")]));
        Assert.Equal(DuplicateReason.SimilarLyrics, similar.Reason);
        Assert.Equal(DuplicateReason.SameCcli, Assert.Single(Find([Make("A", "One two three four", "CCLI 22025"), Make("B", "Een twee drie vier", "22025")])).Reason);
        Assert.Equal(["乙", "甲"], Assert.Single(Titles(Make("甲", "奇异恩典何等甘甜我罪已得赦免"), Make("乙", "奇异恩典，何等甘甜，我罪已得赦免！"))));
    }

    [Fact]
    public void Other_songs_are_left_alone()
    {
        // The same title: a version with fewer verses is the same song, other words are another song.
        Assert.Equal(["Holy", "holy!"], Assert.Single(Titles(Make("Holy", Grace), Make("holy!", "Amazing grace how sweet the sound"), Make("Holy", "Holy holy holy Lord God almighty early in the morning"))));
        Assert.Empty(Titles(Make("Psalm 23", "The Lord is my shepherd I shall not want"), Make("Psalm 24", "The earth is the Lord's and everything in it"), Make(""), Make("")));
        Assert.Empty(Find([]));
    }

    [Fact]
    public void The_copy_that_stays_gets_what_it_lacks()
    {
        var kept = Make("A", Grace, author: "John Newton");
        var copy = Make("B", Grace, "22025", "Newton");
        (copy.SongBook, copy.SongNumber) = ("Opwekking", "1");
        copy.Translations["nl"] = "Genade";
        Assert.True(SongDuplicates.FillMissing(kept, [copy]));
        Assert.Equal(("John Newton", "22025", "Opwekking 1", "Genade"), (kept.Author, kept.Ccli, kept.Reference, kept.Translations["nl"]));
        Assert.False(SongDuplicates.FillMissing(kept, [copy]));
    }

    [Fact]
    public async Task Songs_are_changed_and_deleted_in_one_step()
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("cantibeam-duplicates-").FullName;
        try
        {
            using var songs = new SongRepository(Path.Combine(dir, "songs.db"));
            await songs.InitialiseAsync(ct);
            var (a, b) = (await songs.SaveAsync(Make("A"), ct), await songs.SaveAsync(Make("B"), ct));
            var raised = 0;
            songs.SongsChanged += (_, _) => raised++;
            await songs.UpdateAsync(new Dictionary<long, Func<Song, bool>> { [a] = s => (s.Author = "New") == "New", [999] = _ => throw new InvalidOperationException() }, [b], ct);
            Assert.Equal(1, raised);
            Assert.Equal("New", Assert.Single(await songs.GetAllAsync(ct)).Author);

            // When it fails halfway, nothing has changed.
            var c = await songs.SaveAsync(Make("C"), ct);
            await Assert.ThrowsAsync<InvalidOperationException>(() => songs.UpdateAsync(
                new Dictionary<long, Func<Song, bool>> { [a] = s => (s.Title = "X") == "X", [c] = _ => throw new InvalidOperationException() }, [a], ct));
            Assert.Equal("A", (await songs.GetAsync(a, ct))!.Title);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(dir, recursive: true);
        }
    }
}
