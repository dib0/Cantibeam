using Cantibeam.Import.Songs.Formats;

namespace Cantibeam.Tests;

public sealed class ZionWorxFormatTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-zionworx-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Every_record_of_the_dump_becomes_a_song()
    {
        var path = Path.Combine(_dir, "MainTable.csv");
        await File.WriteAllTextAsync(path,
            "\"1\",\"Amazing Grace\",\"New Britain\",\"Amazing grace, how sweet\r\nthe sound\r\n \r\n\r\n\"\"Twas\"\" grace, that taught\r\n\",\"John Newton\",\"Public Domain\",\"grace\",\"Default\"\r\n"
            + "\r\n"
            + "2,Short,,Only line,,,,\n"
            + "3,Empty,,\" \",,,,", Ct);
        var result = await new ZionWorxFormat().ReadAsync([path], cancellationToken: Ct);
        Assert.Equal(["Amazing Grace", "Short"], result.Songs.Select(s => s.Song.Title));
        var song = result.Songs[0].Song;
        Assert.Equal(("John Newton", "Public Domain", "Also known as: New Britain"), (song.Author, song.Copyright, song.Notes));
        Assert.Equal("Verse 1\nAmazing grace, how sweet\nthe sound\n\nVerse 2\n\"Twas\" grace, that taught", song.Lyrics);
        Assert.Equal(string.Empty, result.Songs[1].Song.Notes);
        Assert.Equal("MainTable.csv: “Empty” has no lyrics and was skipped.", result.Warnings.Single());
    }

    [Fact]
    public async Task Other_csv_files_become_warnings()
    {
        var shortLines = Path.Combine(_dir, "short.csv");
        await File.WriteAllTextAsync(shortLines, "a,b,c\n", Ct);
        var open = Path.Combine(_dir, "open.csv");
        await File.WriteAllTextAsync(open, "1,\"never closed", Ct);
        var result = await new ZionWorxFormat().ReadAsync([shortLines, open], cancellationToken: Ct);
        Assert.Empty(result.Songs);
        Assert.StartsWith("short.csv: This is not a ZionWorx CSV file: each line", result.Warnings[0], StringComparison.Ordinal);
        Assert.Equal("open.csv: This is not a ZionWorx CSV file: a quoted field is not closed.", result.Warnings[1]);
    }
}
