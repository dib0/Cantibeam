using System.Text.Json;
using System.Text.Json.Nodes;

namespace Cantibeam.Core.Settings;

/// <summary>Loads and atomically saves <see cref="AppSettings"/>.</summary>
public sealed class SettingsStore(string path) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// The settings the last <see cref="LoadAsync"/> could not read and left at their defaults (an unknown value written
    /// by a newer version, say), or <c>*</c> when the whole file was unreadable. A copy of the file is kept next to it as
    /// <c>.broken</c>.
    /// </summary>
    public IReadOnlyList<string> UnreadSettings { get; private set; } = [];

    public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        UnreadSettings = [];
        if (!File.Exists(path))
        {
            var fresh = new AppSettings();
            fresh.Migrate();
            return fresh;
        }

        var text = await ReadAsync(cancellationToken).ConfigureAwait(false);
        AppSettings settings;
        try
        {
            settings = JsonSerializer.Deserialize(text, SettingsJsonContext.Default.AppSettings) ?? new AppSettings();
        }
        catch (JsonException)
        {
            // A damaged settings file must not stop the app from starting; keep a copy for diagnosis. One value it
            // cannot read must not cost all the others either: only that setting goes back to its default.
            File.Copy(path, path + ".broken", overwrite: true);
            var dropped = new List<string>();
            settings = Salvage(text, dropped) ?? new AppSettings();
            UnreadSettings = dropped.Count > 0 ? dropped : ["*"];
        }

        if (settings.Migrate())
        {
            // Save at once, so an upgrade such as encrypting the MCP token does not wait for the next change.
            await SaveAsync(settings, cancellationToken).ConfigureAwait(false);
        }

        return settings;
    }

    // The file may be held for a moment by a virus scanner or a cloud-sync program: try again before giving up.
    private async Task<string> ReadAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException) when (attempt < 5)
            {
                await Task.Delay(200 * attempt, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    // Reads what it can: each setting whose value cannot be read is left out (and named in dropped) until the rest
    // reads. Null when the file is no JSON object at all.
    private static AppSettings? Salvage(string text, List<string> dropped)
    {
        JsonObject? root;
        try
        {
            root = JsonNode.Parse(text) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }

        while (root is not null)
        {
            try
            {
                return root.Deserialize(SettingsJsonContext.Default.AppSettings) ?? new AppSettings();
            }
            catch (JsonException ex) when (TopLevelName(ex.Path) is { } name
                                           && root.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)).Key is { } key)
            {
                root.Remove(key);
                dropped.Add(key);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        return null;
    }

    // "$.UiTheme" and "$.Shortcuts.next" give UiTheme and Shortcuts; "$['A b']" gives A b.
    internal static string? TopLevelName(string? jsonPath)
    {
        if (jsonPath is null || !jsonPath.StartsWith('$') || jsonPath.Length < 3)
        {
            return null;
        }

        if (jsonPath[1] == '.')
        {
            var end = jsonPath.IndexOfAny(['.', '['], 2);
            return end < 0 ? jsonPath[2..] : jsonPath[2..end];
        }

        if (jsonPath.StartsWith("$['", StringComparison.Ordinal))
        {
            var end = jsonPath.IndexOf("']", 3, StringComparison.Ordinal);
            return end < 0 ? null : jsonPath[3..end];
        }

        return null;
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var temp = path + ".tmp";
            await using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                await JsonSerializer.SerializeAsync(stream, settings, SettingsJsonContext.Default.AppSettings, cancellationToken).ConfigureAwait(false);
            }

            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();
}
