using Cantibeam.Core;
using System.IO.Compression;
using Cantibeam.Core.Security;
using Cantibeam.Core.Songs;
using Cantibeam.Import.Quelea;

namespace Cantibeam.Import.Songs.Formats;

/// <summary>Quelea song packs (.qsp): a zip with one song XML per entry, as made by Quelea's "Export song pack".</summary>
public sealed class QueleaSongPackFormat : FileSongFormat
{
    private static readonly ArchiveLimits Limits = ArchiveLimits.Default with { MaxEntryBytes = MaxFileBytes };

    public override string Key => "queleasongpack";

    public override string Name => CoreText.T("Quelea song pack");

    public override string Hint => CoreText.T("Pick one or more Quelea song packs (.qsp).");

    public override IReadOnlyList<string> Patterns { get; } = ["*.qsp"];

    protected override async Task<IReadOnlyList<Song>> ReadFileAsync(string path, CancellationToken cancellationToken)
    {
        var songs = new List<Song>();
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        await using var zip = await ZipArchive.CreateAsync(file, ZipArchiveMode.Read, leaveOpen: false, entryNameEncoding: null, cancellationToken).ConfigureAwait(false);
        if (zip.Entries.Count > Limits.MaxEntries)
        {
            throw new InvalidDataException(CoreText.T("The song pack has too many entries."));
        }

        foreach (var entry in zip.Entries.Where(e => e.Length > 0))
        {
            cancellationToken.ThrowIfCancellationRequested();
            SafeArchive.ValidateEntry(entry, Limits);
            await using var stream = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
            buffer.Position = 0;
            var document = ImportText.LoadXml(buffer);
            if (document.Root is { Name.LocalName: "song" } root)
            {
                songs.Add(QueleaSongXml.Parse(root));
            }
        }

        return songs;
    }
}
