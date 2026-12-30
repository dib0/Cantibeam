using Cantibeam.Core.Lyrics;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;
using Cantibeam.Core.Storage;
using Microsoft.Data.Sqlite;

namespace Cantibeam.Tests;

/// <summary>What musicians get with a song: links to listen to it, and its chords as numbers.</summary>
public sealed class SongLinksTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-links-").FullName;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=abc", "https://www.youtube.com/watch?v=abc", "YouTube")]
    [InlineData("  youtu.be/abc ", "https://youtu.be/abc", "YouTube")]
    [InlineData("https://m.youtube.com/watch?v=abc", "https://m.youtube.com/watch?v=abc", "YouTube")]
    [InlineData("https://open.spotify.com/track/1", "https://open.spotify.com/track/1", "Spotify")]
    [InlineData("https://music.apple.com/nl/album/1", "https://music.apple.com/nl/album/1", "Apple Music")]
    [InlineData("http://www.example.org/song.mp3", "http://www.example.org/song.mp3", "example.org")]
    [InlineData("notyoutube.com/x", "https://notyoutube.com/x", "notyoutube.com")]
    public void A_line_with_a_web_address_is_a_link_named_after_its_site(string line, string address, string name)
    {
        var link = Assert.Single(SongLinks.Parse(line));
        Assert.Equal((address, name), (link.Address.AbsoluteUri, link.Name));
        Assert.Null(SongLinks.FirstInvalid(line));
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///C:/song.mp3")]
    [InlineData("ftp://example.org/song.mp3")]
    [InlineData("see the YouTube channel")]
    [InlineData("https://localhost/x")]
    [InlineData("https://user:secret@example.org/x")]
    [InlineData("youtube")]
    [InlineData("mailto:someone@example.org")]
    public void Anything_else_is_no_link(string line)
    {
        Assert.Empty(SongLinks.Parse(line));
        Assert.Null(SongLinks.Address(line));
        Assert.Equal(line, SongLinks.FirstInvalid("https://youtu.be/abc\n" + line));
        Assert.Equal("https://youtu.be/abc", SongLinks.Clean("https://youtu.be/abc\n" + line));
    }

    [Fact]
    public void Links_are_kept_one_per_line_each_once_and_whole()
    {
        Assert.Empty(SongLinks.Parse(null));
        Assert.Null(SongLinks.FirstInvalid(" \r\n "));
        Assert.Null(SongLinks.Address(null));
        Assert.Equal("https://youtu.be/abc\nhttps://open.spotify.com/track/1",
            SongLinks.Clean("youtu.be/abc\r\n\r\nhttps://open.spotify.com/track/1\nhttps://youtu.be/abc"));
        var many = string.Join('\n', Enumerable.Range(0, 60).Select(i => $"https://example.org/a-long-address-of-a-recording/{i:000}"));
        var cleaned = SongLinks.Clean(many);
        Assert.True(cleaned.Length <= SongLinks.MaxLength);
        Assert.All(cleaned.Split('\n'), line => Assert.Matches(@"/\d{3}$", line));
        Assert.Equal(string.Empty, SongLinks.Clean("https://example.org/" + new string('a', 1200)));
    }

    [Theory]
    [InlineData("G", "G", "1")]
    [InlineData("G", "Am7", "2m7")]
    [InlineData("G", "D/F#", "5/7")]
    [InlineData("G", "Csus4", "4sus4")]
    [InlineData("G", "F", "b7")]
    [InlineData("G", "C#dim", "#4dim")]
    [InlineData("Bb", "Eb", "4")]
    [InlineData("Bb", "(Gm)", "(6m)")]
    [InlineData("Am", "Am", "6m")]
    [InlineData("Am", "C", "1")]
    [InlineData("F#m", "E", "5")]
    [InlineData("D", "H7", "6" + "7")]
    [InlineData("", "Am", "Am")]
    [InlineData("?", "Am", "Am")]
    public void A_chord_is_written_as_a_number_of_its_key(string key, string chord, string number)
    {
        Assert.Equal(number, ChordTransposer.ToNumber(chord, key));
    }

    [Fact]
    public void A_chord_line_keeps_its_columns_as_numbers()
    {
        Assert.Equal("1       4   5", ChordTransposer.ToNumberLine("G       C   D", "G"));
        Assert.Equal("6m  b7 1/3", ChordTransposer.ToNumberLine("Em  F G/B", "G"));
        Assert.Equal("b3m #4 5", ChordTransposer.ToNumberLine("Bbm C# D", "G")); // A longer number pushes the next one along.
        Assert.Equal("G  C", ChordTransposer.ToNumberLine("G  C", null));
        Assert.Equal((7, 0, 9, -1, -1), (ChordTransposer.NumberRoot("G"), ChordTransposer.NumberRoot("Am"), ChordTransposer.NumberRoot("F#m7"),
            ChordTransposer.NumberRoot(" "), ChordTransposer.NumberRoot("key of G")));
        Assert.Equal(7, ChordTransposer.NumberRoot("Gmaj7"));
        Assert.Equal("A       D   E", ChordTransposer.TransposeLine("G       C   D", 2));
    }

    [Fact]
    public async Task Links_are_stored_cleaned_and_count_as_content()
    {
        using var repo = new SongRepository(Path.Combine(_dir, "songs.sqlite"));
        await repo.InitialiseAsync(Ct);
        var id = await repo.SaveAsync(new Song { Title = "Song", Lyrics = "Line", Links = "youtu.be/abc\r\nnot a link\nhttps://open.spotify.com/track/1" }, Ct);
        var stored = (await repo.GetAsync(id, Ct))!;
        Assert.Equal("https://youtu.be/abc\nhttps://open.spotify.com/track/1", stored.Links);

        var other = stored.Clone();
        Assert.True(stored.HasSameContent(other));
        other.Links = string.Empty;
        Assert.False(stored.HasSameContent(other));

        // A song that comes from a portal that does not know links keeps the ones it has here.
        stored.Links = string.Empty;
        stored.Title = "Song (new)";
        stored.Modified = stored.Modified.AddMinutes(1);
        await repo.ApplyRemoteSongChangesAsync([stored], [], withoutLinks: new HashSet<Guid> { stored.SyncId }, cancellationToken: Ct);
        var kept = (await repo.GetAsync(id, Ct))!;
        Assert.Equal(("Song (new)", "https://youtu.be/abc\nhttps://open.spotify.com/track/1"), (kept.Title, kept.Links));
        stored.Modified = stored.Modified.AddMinutes(1);
        await repo.ApplyRemoteSongChangesAsync([stored], [], cancellationToken: Ct);
        Assert.Equal(string.Empty, (await repo.GetAsync(id, Ct))!.Links);
    }

    [Fact]
    public async Task A_version_5_database_gets_the_links_column()
    {
        var file = Path.Combine(_dir, "v5.sqlite");
        using (var repo = new SongRepository(file))
        {
            await repo.InitialiseAsync(Ct);
            await repo.SaveAsync(new Song { Title = "Old", Lyrics = "Line" }, Ct);
        }

        using (var connection = new SqliteConnection($"Data Source={file}"))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "ALTER TABLE songs DROP COLUMN links; PRAGMA user_version = 5;";
            cmd.ExecuteNonQuery();
        }

        SqliteConnection.ClearAllPools();
        using var upgraded = new SongRepository(file);
        await upgraded.InitialiseAsync(Ct);
        Assert.Equal(string.Empty, (await upgraded.GetAsync((await upgraded.SearchAsync("Old", cancellationToken: Ct))[0].Id, Ct))!.Links);
        var id = await upgraded.SaveAsync(new Song { Title = "Song", Lyrics = "Line", Links = "https://youtu.be/abc" }, Ct);
        Assert.Equal("https://youtu.be/abc", (await upgraded.GetAsync(id, Ct))!.Links);
    }

    [Fact]
    public void Links_travel_in_schedules_as_web_addresses_only()
    {
        var song = new Song { Title = "Song", Lyrics = "Line", Links = "https://youtu.be/abc" };
        var json = ScheduleFile.ItemsToJson([new SongItem(song)], p => p);
        Assert.Equal("https://youtu.be/abc", Assert.IsType<SongItem>(ScheduleFile.ItemsFromJson(json, p => p)[0]).Song.Links);
        Assert.DoesNotContain("links", ScheduleFile.ItemsToJson([new SongItem(new Song { Title = "Plain", Lyrics = "Line" })], p => p), StringComparison.Ordinal);

        // A schedule file made by hand cannot bring in anything but web addresses.
        var unsafeJson = json.Replace("https://youtu.be/abc", "javascript:alert(1)", StringComparison.Ordinal);
        Assert.Equal(string.Empty, Assert.IsType<SongItem>(ScheduleFile.ItemsFromJson(unsafeJson, p => p)[0]).Song.Links);
    }
}
