using Cantibeam.Core.Lyrics;

namespace Cantibeam.Tests;

public sealed class LyricsFollowerTests
{
    private static readonly string[] Grace = ["Amazing grace! How sweet the sound,", "that saved a wretch like me."];
    private static readonly string[] Lost = ["I once was lost, but now am found,", "was blind, but now I see."];

    private static string[] W(string text) => text.Split(' ');

    [Fact]
    public void Words_are_read_as_a_recogniser_gives_them()
    {
        Assert.Equal(["amazing", "grace", "how", "sweet", "the", "sound"], LyricsFollower.Words([Grace[0]]));
        Assert.Equal(["don't", "o", "heer", "één", "2x", "rock"], LyricsFollower.Words(["Don\u2019t — 'O' Heer, ÉÉN (2x)", "rock'"]));
        Assert.Empty(LyricsFollower.Words(["  ...  ", string.Empty]));
    }

    [Fact]
    public void The_next_slide_comes_just_before_the_end_of_a_slide_that_is_sung()
    {
        var follower = new LyricsFollower(Grace, Lost);
        Assert.True(follower.CanFollow);
        Assert.Contains("wretch", follower.Vocabulary);
        Assert.Contains("blind", follower.Vocabulary);
        Assert.Equal(follower.Vocabulary.Count, follower.Vocabulary.Distinct().Count());

        Assert.False(follower.Hear(W("amazing grace how sweet the sound")));
        Assert.Equal(0.5, follower.Progress);
        Assert.False(follower.Hear(W("that saved a")));
        Assert.True(follower.Hear(W("wretch"))); // two words before the end
        Assert.False(follower.Hear(W("like me"))); // said once
        Assert.Equal(1, follower.Progress);
    }

    [Fact]
    public void Missed_and_misheard_words_do_not_stop_it_and_other_talk_does_not_move_it()
    {
        var follower = new LyricsFollower(Grace, Lost);
        Assert.False(follower.Hear(W("good morning everyone please stand")));
        Assert.Equal(0, follower.Progress);
        // Every other word is heard, with something else in between.
        Assert.False(follower.Hear(W("amazing race how the")));
        Assert.True(follower.Hear(W("that the a wretch")));

        // The end of the slide alone is not enough: most of it must have been sung.
        var late = new LyricsFollower(["one two three four five six seven eight nine ten"], ["eleven twelve"]);
        Assert.False(late.Hear(W("three six nine")));
        Assert.Equal(0.9, late.Progress);
        Assert.True(late.Hear(W("ten")));
    }

    [Fact]
    public void Singing_that_is_already_on_the_next_slide_moves_it_on()
    {
        var follower = new LyricsFollower(Grace, Lost);
        Assert.False(follower.Hear(W("amazing grace")));
        Assert.False(follower.Hear(W("i once"))); // not yet sure
        Assert.True(follower.Hear(W("was")));

        // A word that both slides have does not hide it: "was" is sung on this slide too.
        var shared = new LyricsFollower([Lost[0]], [Lost[1]]);
        Assert.True(shared.Hear(W("was blind but")));

        // A line that both slides share does not move it on early; what follows that line does.
        var same = new LyricsFollower(["Holy is the Lord, holy is the Lord almighty, who was and is"], ["Holy is the Lamb"]);
        Assert.False(same.Hear(W("holy is the lord holy is the lord")));
        Assert.False(same.Hear(W("almighty")));

        // The start of the next slide must come in one go.
        var broken = new LyricsFollower(Grace, Lost);
        Assert.False(broken.Hear(W("i once hello was lost")));
        Assert.True(broken.Hear(W("i once was")));
    }

    [Fact]
    public void A_short_slide_is_shown_to_its_last_word_and_the_last_slide_is_left_alone()
    {
        var shortOne = new LyricsFollower(["Hallelujah, amen"], ["Praise him"]);
        Assert.False(shortOne.Hear(W("hallelujah")));
        Assert.True(shortOne.Hear(W("amen")));

        Assert.False(new LyricsFollower(Grace, null).CanFollow);
        Assert.False(new LyricsFollower(Grace, []).Hear(W("amazing grace how sweet the sound that saved a wretch like me")));
        Assert.False(new LyricsFollower([], Lost).CanFollow); // nothing to sing on this slide
        Assert.Equal(0, new LyricsFollower([], Lost).Progress);
    }
}
