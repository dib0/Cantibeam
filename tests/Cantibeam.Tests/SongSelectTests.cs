using Cantibeam.Core.Lyrics;
using Cantibeam.Import.Songs;
using Cantibeam.Import.Songs.Formats;

namespace Cantibeam.Tests;

public sealed class SongSelectTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-songselect-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    // Made up for the test, in SongSelect's layout.
    private const string Usr = """
        [File]
        Type=SongSelect Import File
        Version=3.0

        [S A1234567]
        Title=Morning Light
        Author=Anna Example | Ben Sample
        Copyright=2020 Example Music (Admin. by Example Publishing)
        Admin=Example Publishing
        Themes=Morning/tPraise
        Keys=G/tA
        Fields=Verse 1/tChorus/tVerse 2
        Words=The morning comes/nThe light is new/tSing out sing out/nThe day is here/tThe evening falls/nThe stars are true
        """;

    private const string Text = """
        Morning Light

        Verse 1
        The morning comes
        The light is new

        CHORUS
        Sing out sing out
        The day is here

        Verse 2
        The evening falls

        The stars are true

        CCLI Song # 1234567
        Anna Example | Ben Sample
        © 2020 Example Music
        (Admin. by Example Publishing)
        For use solely with the SongSelect® Terms of Use. All rights reserved. www.ccli.com
        CCLI License # 99999
        """;

    [Fact]
    public void The_lyrics_file_gives_the_song_with_its_CCLI_number()
    {
        var song = SongSelectFormat.Parse(Usr);
        Assert.Equal("Morning Light", song.Title);
        Assert.Equal("Anna Example, Ben Sample", song.Author);
        Assert.Equal("2020 Example Music (Admin. by Example Publishing)", song.Copyright);
        Assert.Equal("1234567", song.Ccli);
        Assert.Equal("G", song.Key);
        var sections = LyricsParser.Parse(song.Lyrics);
        Assert.Equal(["Verse 1", "Chorus", "Verse 2"], sections.Select(s => s.Title));
        Assert.Equal(["Sing out sing out", "The day is here"], sections[1].Lines);

        Assert.Equal("Old, Style", SongSelectFormat.ParseUsr("[S A1]\nTitle=X\nAuthor=Old/tStyle\nWords=a line").Author);
        Assert.Throws<InvalidDataException>(() => SongSelectFormat.ParseUsr("[File]\nType=Other"));
    }

    [Fact]
    public void The_text_file_gives_the_same_song()
    {
        var song = SongSelectFormat.Parse("﻿" + Text.Replace("\n", "\r\n", StringComparison.Ordinal));
        Assert.Equal("Morning Light", song.Title);
        Assert.Equal("Anna Example, Ben Sample", song.Author);
        Assert.Equal("1234567", song.Ccli);
        Assert.Equal("2020 Example Music, (Admin. by Example Publishing)", song.Copyright);
        var sections = LyricsParser.Parse(song.Lyrics);
        Assert.Equal(["Verse 1", "Chorus", "Verse 2", ""], sections.Select(s => s.Title)); // a blank line splits verse 2
        Assert.Equal(["The morning comes", "The light is new"], sections[0].Lines);

        // Lines before the first heading are a section of their own; no authors line is fine.
        var plain = SongSelectFormat.ParseText("Title\nFirst line\nSecond line\n\nCCLI Song #42\n© 2001 Someone");
        Assert.Equal(("Title", "42", "", "2001 Someone"), (plain.Title, plain.Ccli, plain.Author, plain.Copyright));
        Assert.Equal(["First line", "Second line"], LyricsParser.Parse(plain.Lyrics)[0].Lines);

        Assert.Throws<InvalidDataException>(() => SongSelectFormat.ParseText("Just a song\n\nVerse 1\nWords"));
        Assert.Throws<ArgumentNullException>(() => SongSelectFormat.Parse(null!));
    }

    [Fact]
    public async Task Files_of_both_kinds_import_and_other_text_is_a_warning()
    {
        var usr = Path.Combine(_dir, "morning.usr");
        var txt = Path.Combine(_dir, "morning.txt");
        var other = Path.Combine(_dir, "other.txt");
        await File.WriteAllTextAsync(usr, Usr, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(txt, Text, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(other, "Just words", TestContext.Current.CancellationToken);

        var format = SongFormats.All.OfType<SongSelectFormat>().Single();
        Assert.Equal(["*.usr", "*.txt"], format.Patterns);
        Assert.Equal("songselect", format.Key);
        Assert.NotEmpty(format.Hint);
        var result = await format.ReadAsync([usr, txt, other], cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(2, result.Songs.Count);
        Assert.All(result.Songs, s => Assert.Equal("1234567", s.Song.Ccli));
        Assert.Contains("no CCLI song number", Assert.Single(result.Warnings), StringComparison.Ordinal);
    }
}
