using Cantibeam.Core.Schedules;

namespace Cantibeam.Tests;

public class SectionJumpTests
{
    private static Slide S(string label) => new() { Label = label, Lines = ["x"] };

    private static readonly Slide[] Song =
    [
        S("Verse 1 (1/2)"), S("Verse 1 (2/2)"), S("Chorus"), S("Verse 2"), S("Chorus"), S("Bridge"), S("Chorus"), S("Part 8"),
    ];

    [Fact]
    public void Keys_come_from_the_section_titles()
    {
        Assert.Equal("V1", SectionJump.KeyOf(S("Verse 1 (2/2)")));
        Assert.Equal("PC", SectionJump.KeyOf(S("Pre chorus")));
        Assert.Equal(string.Empty, SectionJump.KeyOf(S("")));
        Assert.Equal(["V1", "C", "V2", "B", "P8"], SectionJump.Keys(Song));
    }

    [Fact]
    public void Finds_the_next_start_of_a_section_going_round()
    {
        Assert.Equal(0, SectionJump.Find(Song, "v1", 1));      // the first part of a split section, also from inside it
        Assert.Equal(2, SectionJump.Find(Song, "C", 0));
        Assert.Equal(4, SectionJump.Find(Song, "C", 2));        // pressed again: the next chorus
        Assert.Equal(2, SectionJump.Find(Song, "C", 6));        // after the last one: back to the first
        Assert.Equal(5, SectionJump.Find(Song, " b ", 0));
        Assert.Equal(3, SectionJump.Find(Song, "V", 0));        // a letter alone goes to the next numbered verse
        Assert.Equal(0, SectionJump.Find(Song, "V", 3));
        Assert.Null(SectionJump.Find(Song, "V3", 0));
        Assert.Null(SectionJump.Find(Song, "E", 0));
        Assert.Null(SectionJump.Find(Song, "", 0));
        Assert.Null(SectionJump.Find(Song, null!, 0));
        Assert.Null(SectionJump.Find([], "C", -1));
        // The same section twice in a row (a repeated chorus in the sequence) has two starts.
        Assert.Equal(1, SectionJump.Find([S("Chorus"), S("Chorus (1/1)")], "C", 0));
        Assert.Throws<ArgumentNullException>(() => SectionJump.Find(null!, "C", 0));
        Assert.Throws<ArgumentNullException>(() => SectionJump.Keys(null!));
        Assert.Throws<ArgumentNullException>(() => SectionJump.KeyOf(null!));
    }
}
