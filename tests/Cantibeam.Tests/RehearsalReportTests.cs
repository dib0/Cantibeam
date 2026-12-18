using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;

namespace Cantibeam.Tests;

/// <summary>The report after a rehearsal: what it finds beyond the pre-service check, and the timing.</summary>
public sealed class RehearsalReportTests
{
    private static SongItem Song(string title, string ccli = "", string copyright = "", string? verses = null) =>
        new(new Song { Title = title, Ccli = ccli, Copyright = copyright, Lyrics = "Verse 1\nOne\n\nVerse 2\nTwo\n\nVerse 3\nThree" }) { Verses = verses };

    [Fact]
    public void Slides_that_do_not_fit_songs_without_a_ccli_number_and_missing_verses_are_found()
    {
        var licensed = Song("Opwekking 733", ccli: "7012345");
        var unlicensed = Song("New song");
        var psalm = Song("Psalm 42", copyright: "Public Domain", verses: "1, 3, 7");
        var notice = new TextItem("Notices", "Coffee");
        var check = new CheckFinding(CheckLevel.Error, "Video: the file x.mp4 was not found.");
        var findings = RehearsalReport.Findings(
            [licensed, unlicensed, psalm, notice],
            [new OverflowingSlide(notice, 0, "1"), new OverflowingSlide(notice, 2, ""), new OverflowingSlide(licensed, 1, "Verse 2")],
            [new CheckFinding(CheckLevel.Warning, "The schedule has changes that are not saved."), check]);

        Assert.Equal(
        [
            "Video: the file x.mp4 was not found.",
            "The schedule has changes that are not saved.",
            "Notices: the text of 1, 3 does not fit on the projector, even at the smallest font size. Split the slide or shorten the text.",
            "Opwekking 733: the text of Verse 2 does not fit on the projector, even at the smallest font size. Split the slide or shorten the text.",
            "New song: has no CCLI song number, so it is not counted in the CCLI report.",
            "Psalm 42: the song has no verse 7.",
        ], findings.Select(f => f.Message));
        Assert.Same(check, findings[0]);
        Assert.Same(notice, findings[2].Item);
        Assert.All(findings.Skip(1), f => Assert.Equal(CheckLevel.Warning, f.Level));
    }

    [Theory]
    [InlineData("Public domain", true)]
    [InlineData("Publiek domein", true)]
    [InlineData("© 2001 Gemeinfrei", true)]
    [InlineData("© 2019 Integrity Music", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Public_domain_songs_need_no_ccli_number(string? copyright, bool free) =>
        Assert.Equal(free, RehearsalReport.IsPublicDomain(copyright));

    [Fact]
    public void The_report_lists_the_time_of_every_item_and_the_findings()
    {
        var welcome = new TextItem("Welcome", "Good morning");
        var song = Song("Psalm 42");
        var blessing = new TextItem("Blessing", "Go in peace");
        var text = RehearsalReport.Text("Sunday 20 December", new DateTime(2026, 12, 20, 9, 30, 0),
            [
                new RehearsalTime(welcome, TimeSpan.FromSeconds(95), 1, 1),
                new RehearsalTime(song, TimeSpan.FromMinutes(4), 2, 3),
                new RehearsalTime(blessing, TimeSpan.Zero, 0, 1),
            ],
            [new CheckFinding(CheckLevel.Error, "Gone."), new CheckFinding(CheckLevel.Warning, "Look.")]);
        var lines = text.Split(Environment.NewLine);
        Assert.StartsWith("Rehearsal of Sunday 20 December, ", lines[0], StringComparison.Ordinal);
        Assert.Equal("Total time: 5:35 for 3 items, of which 1 not reached.", lines[2]);
        Assert.Equal("     1:35  Welcome", lines[3]);
        Assert.Equal("     4:00  Psalm 42  (2 of 3 slides)", lines[4]);
        Assert.Equal("     0:00  Blessing  (not reached)", lines[5]);
        Assert.Equal("Problem: Gone.", lines[7]);
        Assert.Equal("Warning: Look.", lines[8]);

        text = RehearsalReport.Text(string.Empty, DateTime.Now, [new RehearsalTime(welcome, TimeSpan.FromMinutes(61), 1, 1)], []);
        Assert.StartsWith("Rehearsal of the service, ", text, StringComparison.Ordinal);
        Assert.Contains("Total time: 1:01:00 for 1 items.", text, StringComparison.Ordinal);
        Assert.Contains("Nothing was found that needs attention.", text, StringComparison.Ordinal);
    }
}
