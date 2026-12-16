namespace Cantibeam.Core.Settings;

/// <summary>What the stage view shows, for musicians or for a speaker.</summary>
public enum StageLayout
{
    /// <summary>The live slide large, with the first line of the next slide below it.</summary>
    Lyrics,

    /// <summary>The live slide, with the whole next slide below it, for musicians who read ahead.</summary>
    LyricsAndNext,

    /// <summary>The live slide and the first line of the next, with a small picture of the projector.</summary>
    LyricsAndProjector,

    /// <summary>No lyrics: a large clock, the timers and the message, for a speaker.</summary>
    ClockAndTimers,
}

/// <summary>The sizes the stage view's text can have.</summary>
public static class StageText
{
    public const int MinPercent = 100;
    public const int MaxPercent = 200;

    /// <summary>A stored text size kept between 100 and 200%.</summary>
    public static int Clamp(int percent) => Math.Clamp(percent, MinPercent, MaxPercent);

    /// <summary>The layout's name as the phone page knows it.</summary>
    public static string Key(StageLayout layout) => layout switch
    {
        StageLayout.LyricsAndNext => "next",
        StageLayout.LyricsAndProjector => "projector",
        StageLayout.ClockAndTimers => "clock",
        _ => "lyrics",
    };
}
