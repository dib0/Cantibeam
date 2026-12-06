using System.Collections.Concurrent;

namespace Cantibeam.Core.Bible;

/// <summary>Loads every Bible in a folder in parallel and keeps them in memory.</summary>
public sealed class BibleLibrary
{
    private readonly ConcurrentDictionary<string, Bible> _bibles = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<Bible> Bibles => [.. _bibles.Values.OrderBy(b => b.Name, StringComparer.CurrentCultureIgnoreCase)];

    public event EventHandler? Changed;

    public async Task<IReadOnlyList<string>> LoadDirectoryAsync(string directory, CancellationToken cancellationToken = default)
    {
        var errors = new ConcurrentBag<string>();
        if (!Directory.Exists(directory))
        {
            return [];
        }

        var files = Directory.EnumerateFiles(directory, "*.xml", SearchOption.TopDirectoryOnly).ToArray();
        await Parallel.ForEachAsync(files, new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount / 2) },
            async (file, ct) =>
            {
                try
                {
                    var bible = await BibleLoader.LoadAsync(file, ct).ConfigureAwait(false);
                    if (bible.Books.Count > 0)
                    {
                        _bibles[file] = bible;
                    }
                    else
                    {
                        errors.Add($"{Path.GetFileName(file)}: no books found");
                    }
                }
                catch (Exception ex) when (ex is IOException or System.Xml.XmlException or InvalidDataException or UnauthorizedAccessException)
                {
                    errors.Add($"{Path.GetFileName(file)}: {ex.Message}");
                }
            }).ConfigureAwait(false);

        Changed?.Invoke(this, EventArgs.Empty);
        return [.. errors];
    }

    public Bible? Find(string name) =>
        _bibles.Values.FirstOrDefault(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase))
        ?? _bibles.Values.FirstOrDefault(b => string.Equals(Path.GetFileNameWithoutExtension(b.FilePath), name, StringComparison.OrdinalIgnoreCase));
}
