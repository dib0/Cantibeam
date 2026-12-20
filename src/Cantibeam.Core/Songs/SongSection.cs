namespace Cantibeam.Core.Songs;

/// <summary>A titled block of lyrics, such as "Verse 1" or "Chorus".</summary>
public sealed record SongSection(string Title, IReadOnlyList<string> Lines, IReadOnlyList<string> ChordLines)
{
    /// <summary>For each entry in <see cref="Lines"/>, the chord line written above it (empty when none).</summary>
    public IReadOnlyList<string> LineChords { get; init; } = [];

    /// <summary>The comments for the operator, each with the index in <see cref="Lines"/> of the line it belongs to.</summary>
    public IReadOnlyList<(int Line, string Text)> Comments { get; init; } = [];

    public string Text => string.Join('\n', Lines);
}
