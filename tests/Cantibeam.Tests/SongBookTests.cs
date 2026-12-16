using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;
using Cantibeam.Core.Storage;
using Cantibeam.Import.Songs.Formats;
using Microsoft.Data.Sqlite;

namespace Cantibeam.Tests;

/// <summary>Song book and number ("Opwekking 733"): stored, searched as "opw 733", shown in the footer, kept in every format.</summary>
public sealed class SongBookTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-books-").FullName;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("opw 733", "opw", "733")]
    [InlineData("Ps. 42", "Ps", "42")]
    [InlineData("Gez.12a", "Gez", "12a")]
    [InlineData("  868 ", "", "868")]
    [InlineData("Johannes de Heer 251", "Johannes de Heer", "251")]
    [InlineData("Liedboek #868", "Liedboek", "868")]
    public void References_are_read_from_search_text(string text, string book, string number) =>
        Assert.Equal((book, number), SongReference.Parse(text));

    [Theory]
    [InlineData("10000 reasons")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("Amazing grace")]
    public void Text_that_does_not_end_in_a_number_is_no_reference(string? text) => Assert.Null(SongReference.Parse(text));

    [Theory]
    [InlineData("Opwekking", "opw", true)]
    [InlineData("Opwekking", "OPWEKKING", true)]
    [InlineData("Psalmen", "psalm", true)]
    [InlineData("Psalmen", "ps", true)]
    [InlineData("Liedboek", "lb", true)]
    [InlineData("Evangelisches Gesangbuch", "EG", true)]
    [InlineData("Gezangen", "gez", true)]
    [InlineData("Johannes de Heer", "jdh", true)]
    [InlineData("Alléluia", "alleluia", true)]
    [InlineData("Opwekking", "", true)]
    [InlineData("Opwekking", "ps", false)]
    [InlineData("", "opw", false)]
    [InlineData("Liedboek", "lied boek", true)]
    public void Books_match_by_start_initials_or_usual_short_form(string book, string wanted, bool matches) =>
        Assert.Equal(matches, SongReference.BookMatches(book, wanted));

    [Fact]
    public void A_reference_is_book_and_number_and_is_not_repeated_after_a_title_that_has_it()
    {
        Assert.Equal("Opwekking 733", new Song { SongBook = " Opwekking ", SongNumber = "733 " }.Reference);
        Assert.Equal("Opwekking", new Song { SongBook = "Opwekking" }.Reference);
        Assert.Equal("733", new Song { SongNumber = "733" }.Reference);
        Assert.Equal(string.Empty, new Song().Reference);
        Assert.True(SongReference.TitleHasNumber("Psalm 42", "Psalmen 42"));
        Assert.False(SongReference.TitleHasNumber("Als een hert", "Psalmen 42"));
        Assert.False(SongReference.TitleHasNumber("Psalm 42", "Psalmen"));
        Assert.False(new Song { SongBook = "A" }.HasSameContent(new Song { SongBook = "B" }));
        Assert.False(new Song { SongNumber = "1" }.HasSameContent(new Song { SongNumber = "2" }));
    }

    [Fact]
    public void The_footer_starts_with_the_reference_unless_the_title_says_it()
    {
        var song = new Song { Title = "Heer, wijs mij Uw weg", Author = "Writer", SongBook = "Opwekking", SongNumber = "733", Lyrics = "Line" };
        Assert.Equal("Opwekking 733 · Heer, wijs mij Uw weg", new SongItem(song).BuildSlides(new SlideOptions())[0].FooterLines[0]);
        Assert.Equal("Opwekking 733 · \"Heer, wijs mij Uw weg\" by Writer",
            new SongItem(song).BuildSlides(new SlideOptions { ChurchCcliNumber = "12345" })[0].FooterLines[0]);

        var psalm = new Song { Title = "Psalm 42", SongBook = "Psalmen", SongNumber = "42", Lyrics = "Line" };
        Assert.Equal("Psalm 42", new SongItem(psalm).BuildSlides(new SlideOptions())[0].FooterLines[0]);
    }

    [Fact]
    public async Task Songs_are_found_by_book_and_number_first()
    {
        using var repo = new SongRepository(Path.Combine(_dir, "songs.sqlite"));
        await repo.InitialiseAsync(Ct);
        var opw = await repo.SaveAsync(new Song { Title = "Heer, wijs mij Uw weg", SongBook = " Opwekking", SongNumber = "733 ", Lyrics = "Line" }, Ct);
        var psalm = await repo.SaveAsync(new Song { Title = "Als een hert dat verlangt", SongBook = "Psalmen", SongNumber = "42", Lyrics = "Line" }, Ct);
        await repo.SaveAsync(new Song { Title = "Another 42", SongBook = "Liedboek", SongNumber = "42", Lyrics = "Line" }, Ct);
        await repo.SaveAsync(new Song { Title = "Opwekking choir song", Lyrics = "Line" }, Ct);

        var stored = (await repo.GetAsync(opw, Ct))!;
        Assert.Equal(("Opwekking", "733"), (stored.SongBook, stored.SongNumber));

        Assert.Equal([opw], (await repo.SearchAsync("opw 733", cancellationToken: Ct)).Select(s => s.Id));
        Assert.Equal([psalm], (await repo.SearchAsync("Ps. 42", cancellationToken: Ct)).Select(s => s.Id));
        Assert.Equal(2, (await repo.SearchAsync("42", cancellationToken: Ct)).Count(s => s.Reference.EndsWith(" 42", StringComparison.Ordinal)));
        var words = await repo.SearchAsync("opwekking", cancellationToken: Ct);
        Assert.Equal(["Opwekking choir song"], words.Select(s => s.Title));

        var summary = (await repo.GetAllSummariesAsync(Ct)).Single(s => s.Id == opw);
        Assert.Equal("Opwekking 733 · Heer, wijs mij Uw weg", summary.ToString());
        Assert.Equal("Psalm 42 - Writer", new SongSummary(1, "Psalm 42", "Writer", "Psalmen 42").ToString());
        Assert.Equal(["Liedboek", "Opwekking", "Psalmen"], (await repo.SongBooksAsync(Ct)).Order());
    }

    [Fact]
    public async Task A_version_3_database_gets_book_and_number_columns()
    {
        var file = Path.Combine(_dir, "v3.sqlite");
        using (var repo = new SongRepository(file))
        {
            await repo.InitialiseAsync(Ct);
        }

        using (var connection = new SqliteConnection($"Data Source={file}"))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "DROP INDEX ix_songs_number; ALTER TABLE songs DROP COLUMN song_book; ALTER TABLE songs DROP COLUMN song_number; PRAGMA user_version = 3;";
            cmd.ExecuteNonQuery();
        }

        SqliteConnection.ClearAllPools();
        using var upgraded = new SongRepository(file);
        await upgraded.InitialiseAsync(Ct);
        var id = await upgraded.SaveAsync(new Song { Title = "Song", SongBook = "Opwekking", SongNumber = "1", Lyrics = "Line" }, Ct);
        Assert.Equal("Opwekking 1", (await upgraded.GetAsync(id, Ct))!.Reference);
    }

    [Fact]
    public void Book_and_number_travel_in_schedules_and_openlyrics()
    {
        var song = new Song { Title = "Heer, wijs mij Uw weg", SongBook = "Opwekking", SongNumber = "733", Lyrics = "Line" };

        var json = ScheduleFile.ItemsToJson([new SongItem(song)], p => p);
        Assert.Equal("Opwekking 733", Assert.IsType<SongItem>(ScheduleFile.ItemsFromJson(json, p => p)[0]).Song.Reference);
        var plain = ScheduleFile.ItemsToJson([new SongItem(new Song { Title = "Plain", Lyrics = "Line" })], p => p);
        Assert.DoesNotContain("songBook", plain, StringComparison.Ordinal);

        var xml = SongExport.ToOpenLyrics(song, DateTimeOffset.UnixEpoch);
        Assert.Contains("<songbook name=\"Opwekking\" entry=\"733\" />", xml.ToString(), StringComparison.Ordinal);
        Assert.Equal("Opwekking 733", OpenLyricsFormat.Parse(System.Xml.Linq.XDocument.Parse(xml.ToString())).Reference);
        var bookOnly = SongExport.ToOpenLyrics(new Song { Title = "T", SongBook = "Opwekking", Lyrics = "Line" }, DateTimeOffset.UnixEpoch).ToString();
        Assert.Contains("<songbook name=\"Opwekking\" />", bookOnly, StringComparison.Ordinal);
    }

    [Fact]
    public void Songbeamer_files_give_book_and_number()
    {
        Assert.Equal(("Feiern & Loben", "123"), Book(SongBeamerFormat.Parse("#Title=One\n#Songbook=Feiern & Loben / 123\n---\nLine")));
        Assert.Equal(("Gotteslob", string.Empty), Book(SongBeamerFormat.Parse("#Title=One\n#SongBook=Gotteslob\n---\nLine")));

        static (string, string) Book(Song song) => (song.SongBook, song.SongNumber);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Openlp_databases_give_the_first_book_of_each_song(bool newLayout)
    {
        var path = Path.Combine(_dir, "openlp.sqlite");
        var lyrics = "<song><lyrics><verse type=\"v\" label=\"1\"><![CDATA[Line]]></verse></lyrics></song>";
        var schema = newLayout
            ? $"""
               CREATE TABLE songs (id INTEGER PRIMARY KEY, title TEXT, lyrics TEXT);
               CREATE TABLE song_books (id INTEGER PRIMARY KEY, name TEXT);
               CREATE TABLE songs_songbooks (songbook_id INTEGER, song_id INTEGER, entry TEXT);
               INSERT INTO song_books VALUES (1, 'Opwekking'), (2, 'Zingende Gezegend');
               INSERT INTO songs_songbooks VALUES (2, 1, '5'), (1, 1, '733');
               """
            : $"""
               CREATE TABLE songs (id INTEGER PRIMARY KEY, title TEXT, lyrics TEXT, song_book_id INTEGER, song_number TEXT);
               CREATE TABLE song_books (id INTEGER PRIMARY KEY, name TEXT);
               INSERT INTO song_books VALUES (1, 'Opwekking');
               """;
        using (var connection = new SqliteConnection($"Data Source={path}"))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = schema + $"""

                CREATE TABLE authors (id INTEGER PRIMARY KEY, display_name TEXT);
                CREATE TABLE authors_songs (author_id INTEGER, song_id INTEGER);
                INSERT INTO songs (id, title, lyrics) VALUES (1, 'Heer, wijs mij Uw weg', '{lyrics}'), (2, 'No book', '{lyrics}');
                """ + (newLayout ? string.Empty : "UPDATE songs SET song_book_id = 1, song_number = '733' WHERE id = 1;");
            cmd.ExecuteNonQuery();
        }

        var result = await new OpenLpFormat().ReadAsync([path], cancellationToken: Ct);
        Assert.Equal(["Opwekking 733", string.Empty], result.Songs.Select(s => s.Song.Reference));
    }
}
