namespace Cantibeam.Core.Songs;

/// <summary>A titled block of lyrics, such as "Verse 1" or "Chorus".</summary>
public sealed record SongSection(string Title, IReadOnlyList<string> Lines, IReadOnlyList<string> ChordLines)
{
    public string Text => string.Join('\n', Lines);
}
