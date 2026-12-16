using Cantibeam.Import.Songs.Formats;

namespace Cantibeam.Tests;

public sealed class OpenSongFormatTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-opensong-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Song = """
        <?xml version="1.0" encoding="UTF-8"?>
        <song>
          <title>Amazing Grace</title>
          <author>John Newton</author>
          <copyright>Public Domain</copyright>
          <ccli>22025</ccli>
          <key>G</key>
          <capo print="false">2</capo>
          <hymn_number>45</hymn_number>
          <presentation>V1 C V2 C</presentation>
          <lyrics>[V]
        .G           C       G
        1 Amazing grace, how sweet the sound
        2 'Twas grace that taught my heart to fear
        .G              D
        1 That saved a wretch like me|
        2 And grace my fears relieved
        [C]
        ; sing twice
        .C       G
         My chains are gone,|| I've been_ set free
         My God, my Saviour
        </lyrics>
        </song>
        """;

    [Fact]
    public async Task An_OpenSong_file_keeps_its_chords_numbered_verses_and_order()
    {
        var path = Path.Combine(_dir, "Amazing Grace");
        await File.WriteAllTextAsync(path, Song, Ct);
        var result = await new OpenSongFormat().ReadAsync([path], cancellationToken: Ct);
        Assert.Empty(result.Warnings);
        var song = result.Songs.Single().Song;
        Assert.Equal(("Amazing Grace", "John Newton", "Public Domain", "22025"), (song.Title, song.Author, song.Copyright, song.Ccli));
        Assert.Equal(("G", "2", "45"), (song.Key, song.Capo, song.SongNumber));
        Assert.Equal(
            """
            Verse 1
            G           C       G
             Amazing grace, how sweet the sound
            G              D
             That saved a wretch like me

            Verse 2
            G           C       G
             'Twas grace that taught my heart to fear
            G              D
             And grace my fears relieved

            Chorus
            C       G
            My chains are gone,  I've been set free
            My God, my Saviour
            """.Replace("\r\n", "\n", StringComparison.Ordinal),
            song.Lyrics);
        Assert.Equal("V1 C V2 C", song.Sequence);
    }

    [Fact]
    public void Chords_of_numbered_verses_do_not_spill_onto_plain_lines()
    {
        var (sections, codes) = OpenSongFormat.Sections("[V1]\n.D\n1 One\n2 Two\n Plain line\n[X]\nOther\n[]\n");
        Assert.Equal(["Verse 1", "Verse 1", "Verse 2", "X"], sections.Select(s => s.Title));
        Assert.Equal(["Plain line"], sections[0].Lines);
        Assert.Equal(["D", " One"], sections[1].Lines);
        Assert.Contains(("X", "X"), codes);
    }

    [Fact]
    public async Task Files_that_are_not_OpenSong_songs_become_warnings()
    {
        var path = Path.Combine(_dir, "notes.xml");
        await File.WriteAllTextAsync(path, "<set name=\"Sunday\"/>", Ct);
        var result = await new OpenSongFormat().ReadAsync([path], cancellationToken: Ct);
        Assert.Empty(result.Songs);
        Assert.Equal("notes.xml: This is not an OpenSong song file.", result.Warnings.Single());
        Assert.Contains("*.*", new OpenSongFormat().Patterns);
    }
}
