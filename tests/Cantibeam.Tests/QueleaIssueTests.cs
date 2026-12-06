using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;
using Cantibeam.Core.Storage;
using Cantibeam.Core.Themes;

namespace Cantibeam.Tests;

/// <summary>Regression tests for problems reported against Quelea that also apply to Cantibeam.</summary>
public sealed class QueleaIssueTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-issues-").FullName;

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public async Task Quelea_323_finds_chinese_songs_by_part_of_the_title_or_lyrics()
    {
        var ct = TestContext.Current.CancellationToken;
        using var repo = new SongRepository(Path.Combine(_dir, "db.sqlite"));
        await repo.InitialiseAsync(ct);
        await repo.SaveAsync(new Song { Title = "奇异恩典", Lyrics = "奇异恩典何等甘甜\n我罪已得赦免" }, ct);
        await repo.SaveAsync(new Song { Title = "我心灵得安宁", Lyrics = "有时享平安如江河" }, ct);
        await repo.SaveAsync(new Song { Title = "100% Grace_Song", Lyrics = "x" }, ct);

        Assert.Equal("奇异恩典", Assert.Single(await repo.SearchAsync("恩典", cancellationToken: ct)).Title);
        Assert.Equal("我心灵得安宁", Assert.Single(await repo.SearchAsync("平安", cancellationToken: ct)).Title);

        // Title matches rank before lyric matches; several terms must all match.
        var both = await repo.SearchAsync("我", cancellationToken: ct);
        Assert.Equal(["我心灵得安宁", "奇异恩典"], both.Select(s => s.Title));
        Assert.Single(await repo.SearchAsync("奇异 赦免", cancellationToken: ct));

        // LIKE wildcards typed by the user are literal characters.
        Assert.Empty(await repo.SearchAsync("恩% _", cancellationToken: ct));
    }

    [Fact]
    public void Quelea_615_splits_long_chinese_passages_and_marks_them_as_prose()
    {
        var verse = new string('神', 200); // 200 characters count as 400 Latin widths.
        var item = new BiblePassageItem("约翰福音 3:16-17", "CUV", [new PassageVerse(3, 16, verse), new PassageVerse(3, 17, verse)]);

        var slides = item.BuildSlides(new SlideOptions { MaxVersesPerSlide = 5 });

        Assert.Equal(2, slides.Count);
        Assert.All(slides, s => Assert.True(s.IsProse));
        Assert.Equal(400, BiblePassageItem.DisplayLength(verse));
        Assert.Equal(5, BiblePassageItem.DisplayLength("Grace"));
    }

    [Fact]
    public void Song_lyrics_are_not_prose_so_lines_stay_whole()
    {
        var slides = new SongItem(new Song { Title = "S", Lyrics = "Verse 1\nLine" }).BuildSlides(new SlideOptions());
        Assert.False(Assert.Single(slides).IsProse);
    }

    [Theory]
    [InlineData("", new[] { "Amazing Grace", "John Newton (22025)", "© Public Domain" })]
    [InlineData("12345", new[] { "\"Amazing Grace\" by John Newton", "© Public Domain", "CCLI song #22025 · CCLI licence #12345" })]
    public void Quelea_222_footer_shows_copyright_and_ccli_numbers(string licence, string[] expected)
    {
        var song = new Song { Title = "Amazing Grace", Author = "John Newton", Ccli = "22025", Copyright = "Public Domain", Lyrics = "Verse 1\nx" };
        var slide = new SongItem(song).BuildSlides(new SlideOptions { ChurchCcliNumber = licence })[0];
        Assert.Equal(expected, slide.FooterLines);
    }

    [Fact]
    public void Uppercase_and_margin_round_trip_and_are_omitted_when_unused()
    {
        var theme = Theme.Default with { Name = "Caps", Uppercase = true, MarginPercent = 7.5 };
        var parsed = QueleaThemeFormat.Parse(QueleaThemeFormat.Format(theme));
        Assert.True(parsed.Uppercase);
        Assert.Equal(7.5, parsed.MarginPercent);

        var plain = QueleaThemeFormat.Format(Theme.Default);
        Assert.DoesNotContain("uppercase", plain, StringComparison.Ordinal);
        Assert.DoesNotContain("margin", plain, StringComparison.Ordinal);

        // Out-of-range margins from a hand-edited file are clamped.
        Assert.Equal(30, QueleaThemeFormat.Parse("themename:x$margin:95").MarginPercent);
    }
}
