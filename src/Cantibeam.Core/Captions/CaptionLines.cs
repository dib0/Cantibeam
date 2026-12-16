namespace Cantibeam.Core.Captions;

/// <summary>
/// The words shown as live captions: what was said last, as at most two lines, the newest at the bottom. Older
/// words scroll off the top.
/// </summary>
public sealed class CaptionLines(int lineLength = 60, int lineCount = 2)
{
    private readonly List<string> _lines = [];

    /// <summary>The lines to show now, oldest first.</summary>
    public IReadOnlyList<string> Lines => _lines;

    /// <summary>The lines as one text.</summary>
    public string Text => string.Join(Environment.NewLine, _lines);

    /// <summary>Adds what was just said.</summary>
    public void Add(string? text)
    {
        foreach (var word in (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (_lines.Count == 0 || _lines[^1].Length + 1 + word.Length > lineLength)
            {
                _lines.Add(word);
            }
            else
            {
                _lines[^1] += " " + word;
            }
        }

        while (_lines.Count > lineCount)
        {
            _lines.RemoveAt(0);
        }
    }

    /// <summary>Clears the captions.</summary>
    public void Clear() => _lines.Clear();
}
