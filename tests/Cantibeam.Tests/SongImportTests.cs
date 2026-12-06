using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Cantibeam.Core.Lyrics;
using Cantibeam.Core.Songs;
using Cantibeam.Import.Songs;
using Cantibeam.Import.Songs.Formats;
using Microsoft.Data.Sqlite;

namespace Cantibeam.Tests;

public sealed class SongImportTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-songimport-").FullName;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private static string[] Lines(string lyrics) => lyrics.Split('\n');

    [Fact]
    public void Inline_chords_become_chord_lines_above_the_lyric()
    {
        Assert.Equal(("G       C", "Amazing grace"), InlineChords.Split("[G]Amazing [C]grace"));
        Assert.Equal(("   G", "Amazing"), InlineChords.Split("Ama[G]zing"));
        Assert.Equal(("G C", "Lord"), InlineChords.Split("[G][C]Lord"));
        Assert.Equal((string.Empty, "No chords"), InlineChords.Split("No chords"));
        Assert.Equal(["G       C", "Amazing grace", "plain"], InlineChords.ToChordLines(["[G]Amazing [C]grace", "plain"]));
    }

    [Fact]
    public void Reads_openlyrics_with_chords_translations_and_verse_order()
    {
        const string xml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <song xmlns="http://openlyrics.info/namespace/2009/song" version="0.8">
              <properties>
                <titles><title>Amazing Grace</title></titles>
                <authors><author>John Newton</author><author type="translation">Someone</author></authors>
                <copyright>Public Domain</copyright>
                <ccliNo>22025</ccliNo>
                <key>G</key>
                <verseOrder>v1 c v2 c</verseOrder>
              </properties>
              <lyrics>
                <verse name="v1" lang="en"><lines><chord name="G"/>Amazing grace how <chord name="C"/>sweet<br/>
                  the sound</lines></verse>
                <verse name="c" lang="en"><lines>Chorus line</lines></verse>
                <verse name="v2" lang="en"><lines>Second <tag name="b">verse</tag></lines></verse>
                <verse name="v1" lang="nl"><lines>Genade zo oneindig groot</lines></verse>
              </lyrics>
            </song>
            """;
        var song = OpenLyricsFormat.Parse(XDocument.Parse(xml));

        Assert.Equal("Amazing Grace", song.Title);
        Assert.Equal("John Newton", song.Author);
        Assert.Equal("22025", song.Ccli);
        Assert.Equal("G", song.Key);
        Assert.Equal(["Verse 1", "G                 C", "Amazing grace how sweet", "the sound", "", "Chorus", "Chorus line", "", "Verse 2", "Second verse"], Lines(song.Lyrics));
        Assert.Equal("V1 C V2 C", song.Sequence);
        Assert.Equal("Verse 1\nGenade zo oneindig groot", song.Translations["nl"]);

        // The result splits into the right sections, in order, with the chords kept off the slides.
        var sections = song.GetSectionsInSequence();
        Assert.Equal(["Verse 1", "Chorus", "Verse 2", "Chorus"], sections.Select(s => s.Title));
        Assert.Equal(["Amazing grace how sweet", "the sound"], sections[0].Lines);
    }

    [Fact]
    public void Reads_openlyrics_09_chords()
    {
        const string xml = """
            <song xmlns="http://openlyrics.info/namespace/2009/song" version="0.9">
              <properties><titles><title>T</title></titles></properties>
              <lyrics><verse name="v1"><lines><chord root="D" structure="min7" bass="F">Lord</chord> I lift</lines></verse></lyrics>
            </song>
            """;
        Assert.Equal(["Verse 1", "Dm7/F", "Lord I lift"], Lines(OpenLyricsFormat.Parse(XDocument.Parse(xml)).Lyrics));
    }

    [Fact]
    public async Task Rejects_xml_with_a_dtd()
    {
        var path = Path.Combine(_dir, "evil.xml");
        await File.WriteAllTextAsync(path, "<?xml version=\"1.0\"?><!DOCTYPE song [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><song><properties/></song>", TestContext.Current.CancellationToken);
        var result = await new OpenLyricsFormat().ReadAsync([path], cancellationToken: TestContext.Current.CancellationToken);
        Assert.Empty(result.Songs);
        Assert.Single(result.Warnings);
    }

    [Fact]
    public async Task Reads_an_openlp_database()
    {
        var ct = TestContext.Current.CancellationToken;
        var path = Path.Combine(_dir, "songs.sqlite");
        using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE songs (id INTEGER PRIMARY KEY, title TEXT, alternate_title TEXT, lyrics TEXT, verse_order TEXT, copyright TEXT, comments TEXT, ccli_number TEXT, temporary BOOLEAN);
                CREATE TABLE authors (id INTEGER PRIMARY KEY, first_name TEXT, last_name TEXT, display_name TEXT);
                CREATE TABLE authors_songs (author_id INTEGER, song_id INTEGER, author_type TEXT);
                INSERT INTO authors VALUES (1, 'John', 'Newton', 'John Newton');
                INSERT INTO authors_songs VALUES (1, 1, 'words');
                INSERT INTO songs VALUES (1, 'Amazing Grace', '', '<?xml version=''1.0'' encoding=''UTF-8''?><song version="1.0"><lyrics><verse label="1" type="v"><![CDATA[{r}A[G]mazing grace{/r}
                [---]
                how sweet]]></verse><verse label="1" type="c"><![CDATA[Chorus text]]></verse></lyrics></song>', 'v1 c1 v1', '© PD', '', '22025', 0);
                INSERT INTO songs VALUES (2, 'Temporary', '', '<song><lyrics><verse label="1" type="v">x</verse></lyrics></song>', '', '', '', '', 1);
                """;
            command.ExecuteNonQuery();
        }

        var result = await new OpenLpFormat().ReadAsync([path], cancellationToken: ct);
        var song = Assert.Single(result.Songs).Song;
        Assert.Equal("Amazing Grace", song.Title);
        Assert.Equal("John Newton", song.Author);
        Assert.Equal("22025", song.Ccli);
        Assert.Equal(["Verse 1", " G", "Amazing grace", "how sweet", "", "Chorus 1", "Chorus text"], Lines(song.Lyrics));
        Assert.Equal("V1 C1 V1", song.Sequence);
    }

    [Fact]
    public void Reads_chordpro_with_environments_comments_and_repeats()
    {
        const string text = """
            # a comment
            {title: Amazing Grace}
            {artist: John Newton}
            {key: G}
            {ccli: 22025}

            [G]Amazing [C]grace
            how sweet the sound

            {soc}
            [D]Praise him
            {eoc}

            {comment: Bridge}
            Bridge line

            Second verse
            {chorus}
            {sot}
            e|---0---|
            {eot}
            {new_song}
            {t: Second song}
            Only line
            """;
        var songs = ChordProFormat.Parse(text);

        Assert.Equal(2, songs.Count);
        var song = songs[0];
        Assert.Equal("Amazing Grace", song.Title);
        Assert.Equal("John Newton", song.Author);
        Assert.Equal("G", song.Key);
        Assert.Equal("22025", song.Ccli);
        Assert.Equal(["Verse 1", "G       C", "Amazing grace", "how sweet the sound", "", "Chorus", "D", "Praise him", "", "Bridge", "Bridge line", "", "Verse 2", "Second verse"], Lines(song.Lyrics));
        Assert.Equal("V1 C B V2 C", song.Sequence);
        Assert.Equal("Second song", songs[1].Title);
    }

    [Fact]
    public void Reads_songbeamer_with_two_languages()
    {
        const string text = """
            #LangCount=2
            #Title=Amazing Grace
            #Author=John Newton
            #(c)=Public Domain
            #CCLI=22025
            #VerseOrder=Verse 1,Refrain,Verse 1
            ---
            Verse 1
            Amazing grace
            Genade zo groot
            how sweet the sound
            hoe zoet de klank
            ---
            that saved a wretch
            die mij verloren
            ---
            Refrain
            Praise
            Lof
            """;
        var song = SongBeamerFormat.Parse(text);
        Assert.Equal("Amazing Grace", song.Title);
        Assert.Equal("Public Domain", song.Copyright);
        Assert.Equal(["Verse 1", "Amazing grace", "how sweet the sound", "that saved a wretch", "", "Refrain", "Praise"], Lines(song.Lyrics));
        Assert.Equal("Verse 1\nGenade zo groot\nhoe zoet de klank\ndie mij verloren\n\nRefrain\nLof", song.Translations["Language 2"]);
        Assert.Equal("V1 R V1", song.Sequence);
    }

    [Fact]
    public void Converts_rtf_to_text()
    {
        const string rtf = @"{\rtf1\ansi\ansicpg1252\deff0{\fonttbl{\f0 Tahoma;}}{\colortbl ;\red0\green0\blue0;}{\*\generator x}\pard Verse 1\par Caf\'e9 " + @"\" + @"u8364?uro\line second\par\par Chorus\par Text \{braces\}}";
        Assert.Equal("Verse 1\nCafé €uro\nsecond\n\nChorus\nText {braces}", RtfText.ToPlainText(rtf));
    }

    [Fact]
    public async Task Reads_easyworship_6_databases()
    {
        var ct = TestContext.Current.CancellationToken;
        var data = Directory.CreateDirectory(Path.Combine(_dir, "Default", "v6.1", "Databases", "Data")).FullName;
        Execute(Path.Combine(data, "Songs.db"), """
            CREATE TABLE song (rowid INTEGER PRIMARY KEY, title TEXT, author TEXT, copyright TEXT, administrator TEXT, description TEXT, reference_number TEXT);
            INSERT INTO song VALUES (5, 'Amazing Grace', 'John Newton', 'Public Domain', 'Admin', '', '22025');
            """);
        Execute(Path.Combine(data, "SongWords.db"), """
            CREATE TABLE word (rowid INTEGER PRIMARY KEY, song_id INTEGER, words TEXT);
            INSERT INTO word VALUES (1, 5, '{\rtf1\ansi{\fonttbl{\f0 Tahoma;}}\pard Verse 1\par Amazing grace\par\par\par Chorus\par Praise\par}');
            """);

        var result = await new EasyWorshipFormat().ReadAsync([Path.Combine(_dir, "Default")], cancellationToken: ct);
        var song = Assert.Single(result.Songs).Song;
        Assert.Equal("Amazing Grace", song.Title);
        Assert.Equal("22025", song.Ccli);
        Assert.Equal("Verse 1\nAmazing grace\n\nChorus\nPraise", song.Lyrics);
    }

    [Fact]
    public void Reads_propresenter_6_with_arrangement()
    {
        static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s));
        var xml = $"""
            <RVPresentationDocument CCLISongTitle="Amazing Grace" CCLIAuthor="John Newton" CCLISongNumber="22025" CCLICopyrightYear="1779" CCLIPublisher="PD">
              <array rvXMLIvarName="groups">
                <RVSlideGrouping name="Verse 1" uuid="A"><array rvXMLIvarName="slides">
                  <RVDisplaySlide><array rvXMLIvarName="displayElements"><RVTextElement><NSString rvXMLIvarName="PlainText">{B64("Amazing grace\r\nhow sweet")}</NSString></RVTextElement></array></RVDisplaySlide>
                  <RVDisplaySlide><array rvXMLIvarName="displayElements"><RVTextElement><NSString rvXMLIvarName="RTFData">{B64(@"{\rtf1\ansi that saved\par}")}</NSString></RVTextElement></array></RVDisplaySlide>
                </array></RVSlideGrouping>
                <RVSlideGrouping name="Chorus" uuid="B"><array rvXMLIvarName="slides">
                  <RVDisplaySlide><array rvXMLIvarName="displayElements"><RVTextElement><NSString rvXMLIvarName="PlainText">{B64("Praise")}</NSString></RVTextElement></array></RVDisplaySlide>
                </array></RVSlideGrouping>
              </array>
              <array rvXMLIvarName="arrangements"><RVSongArrangement name="Main"><array rvXMLIvarName="groupIDs"><NSString>A</NSString><NSString>B</NSString><NSString>A</NSString></array></RVSongArrangement></array>
            </RVPresentationDocument>
            """;
        var song = ProPresenterFormat.Parse(XDocument.Parse(xml), "file");
        Assert.Equal("Amazing Grace", song.Title);
        Assert.Equal("22025", song.Ccli);
        Assert.Equal("1779 PD", song.Copyright);
        Assert.Equal(["Verse 1", "Amazing grace", "how sweet", "that saved", "", "Chorus", "Praise"], Lines(song.Lyrics));
        Assert.Equal("V1 C V1", song.Sequence);
    }

    [Fact]
    public async Task Reads_a_quelea_song_pack()
    {
        var path = Path.Combine(_dir, "pack.qsp");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            using var writer = new StreamWriter(zip.CreateEntry("1.xml").Open());
            await writer.WriteAsync("<song><title>Packed</title><author>A</author><lyrics><section title=\"Verse 1\"><lyrics>Line one\nLine two</lyrics></section></lyrics></song>");
        }

        var result = await new QueleaSongPackFormat().ReadAsync([path], cancellationToken: TestContext.Current.CancellationToken);
        var song = Assert.Single(result.Songs).Song;
        Assert.Equal("Packed", song.Title);
        Assert.Equal("Verse 1\nLine one\nLine two", song.Lyrics);
    }

    [Fact]
    public async Task Reads_text_files_in_windows_1252_and_names_songs_after_the_file()
    {
        var path = Path.Combine(_dir, "Café song.txt");
        await File.WriteAllBytesAsync(path, [.. "Verse 1\nCaf"u8, 0xE9, (byte)'\n'], TestContext.Current.CancellationToken);
        var result = await new PlainTextFormat().ReadAsync([path], cancellationToken: TestContext.Current.CancellationToken);
        var song = Assert.Single(result.Songs).Song;
        Assert.Equal("Café song", song.Title);
        Assert.Equal("Verse 1\nCafé", song.Lyrics);
    }

    [Fact]
    public async Task Imported_songs_update_instead_of_duplicating_when_imported_again()
    {
        var ct = TestContext.Current.CancellationToken;
        var path = Path.Combine(_dir, "song.cho");
        await File.WriteAllTextAsync(path, "{title: Once}\nLine", ct);
        using var repo = new Core.Storage.SongRepository(Path.Combine(_dir, "db.sqlite"));
        await repo.InitialiseAsync(ct);
        var format = new ChordProFormat();
        for (var i = 0; i < 2; i++)
        {
            var result = await format.ReadAsync([path], cancellationToken: ct);
            await repo.ImportAsync(result.Songs.Select(s => (s.Song, format.Key, s.SourceId)), cancellationToken: ct);
        }

        Assert.Equal(1, await repo.CountAsync(ct));
    }

    private static void Execute(string path, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
