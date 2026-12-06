using Cantibeam.Core;
using Cantibeam.Core.Songs;

namespace Cantibeam.Import.Songs.Formats;

/// <summary>
/// Plain text files, one song each: the file name is the title, the contents the lyrics, with blank
/// lines between sections (Quelea's own layout, also what most programs export as text).
/// </summary>
public sealed class PlainTextFormat : FileSongFormat
{
    private const char ByteOrderMark = (char)0xFEFF;

    public override string Key => "text";

    public override string Name => CoreText.T("Plain text files");

    public override string Hint => CoreText.T("Pick one or more .txt files: the file name becomes the title, blank lines separate verses.");

    public override IReadOnlyList<string> Patterns { get; } = ["*.txt"];

    protected override async Task<IReadOnlyList<Song>> ReadFileAsync(string path, CancellationToken cancellationToken)
    {
        var text = await ImportText.ReadAsync(path, cancellationToken).ConfigureAwait(false);
        var lyrics = text.ReplaceLineEndings("\n").Trim('\n', ' ', ByteOrderMark);
        return [new Song { Title = Path.GetFileNameWithoutExtension(path), Lyrics = lyrics }];
    }
}
