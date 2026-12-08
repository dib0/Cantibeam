using System.Text.Json;

namespace Cantibeam.Core.Settings;

/// <summary>Loads and atomically saves <see cref="AppSettings"/>.</summary>
public sealed class SettingsStore(string path) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path))
        {
            var fresh = new AppSettings();
            fresh.Migrate();
            return fresh;
        }

        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
            var settings = await JsonSerializer.DeserializeAsync(stream, SettingsJsonContext.Default.AppSettings, cancellationToken).ConfigureAwait(false)
                           ?? new AppSettings();
            if (settings.Migrate())
            {
                // Save at once, so an upgrade such as encrypting the MCP token does not wait for the next change.
                await stream.DisposeAsync().ConfigureAwait(false);
                await SaveAsync(settings, cancellationToken).ConfigureAwait(false);
            }

            return settings;
        }
        catch (JsonException)
        {
            // A damaged settings file must not stop the app from starting; keep a copy for diagnosis.
            File.Copy(path, path + ".broken", overwrite: true);
            return new AppSettings();
        }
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
