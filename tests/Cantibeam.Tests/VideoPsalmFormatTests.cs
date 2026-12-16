using Cantibeam.Import.Songs.Formats;

namespace Cantibeam.Tests;

public sealed class VideoPsalmFormatTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-videopsalm-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // As VideoPsalm writes it: keys without quotes, numbers and true bare, line breaks inside strings.
    private const string Book = "\uFEFF{Guid:\"abc\",Text:\"Hymns of praise\",Songs:[{ID:12,Composer:\"W. Bradbury\",Author:\"A. Author\",Copyright:\"Public\nDomain\",CCLI:\"22025\",Memo1:\"Slow\",Memo2:\"\",Text:\"Amazing Grace\",Verses:[{ID:1,Tag:1,Text:\"[G]Amazing grace, how [C]sweet\nthe sound\"},{ID:2,Text:\"<b>Twas</b> grace \\\"that\\\" taught\"},{ID:3},{ID:4,Text:\"  \"}],Visible:true,Offset:-5},{Text:\"Same\",Author:\"X\",Composer:\"X\",Verses:[{Text:\"One line\"}]},5]}";

    [Fact]
    public async Task A_song_book_gives_every_song_with_its_verses_and_chords()
    {
        var path = Path.Combine(_dir, "hymns.json");
        await File.WriteAllTextAsync(path, Book, Ct);
        var result = await new VideoPsalmFormat().ReadAsync([path], cancellationToken: Ct);
        Assert.Empty(result.Warnings);
        Assert.Equal(2, result.Songs.Count);
        var song = result.Songs[0].Song;
        Assert.Equal(("Amazing Grace", "A. Author, W. Bradbury", "Public Domain", "22025"), (song.Title, song.Author, song.Copyright, song.Ccli));
        Assert.Equal(("Hymns of praise", "Slow"), (song.SongBook, song.Notes));
        Assert.Equal("Verse 1\nG                  C\nAmazing grace, how sweet\nthe sound\n\nVerse 2\nTwas grace \"that\" taught", song.Lyrics);
        Assert.Equal("X", result.Songs[1].Song.Author);
    }

    [Fact]
    public async Task Other_files_become_warnings()
    {
        var path = Path.Combine(_dir, "other.json");
        await File.WriteAllTextAsync(path, "{\"Name\":\"x\"}", Ct);
        var broken = Path.Combine(_dir, "broken.json");
        await File.WriteAllTextAsync(broken, "{Songs:[", Ct);
        var result = await new VideoPsalmFormat().ReadAsync([path, broken], cancellationToken: Ct);
        Assert.Empty(result.Songs);
        Assert.Equal(["other.json: This is not a VideoPsalm song book.", "broken.json: This is not a VideoPsalm song book."], result.Warnings);
        Assert.Equal("{\"a\":\"1.5\",\"b\":\"x\\ny\"}", VideoPsalmFormat.ToJson("{a:1.5,b:\"x\r\ny\"}"));
    }
}
