using System.Reflection;
using Cantibeam.Core.Updates;

namespace Cantibeam.App.Services;

/// <summary>Asks GitHub whether a newer Cantibeam has been released than the one running.</summary>
public sealed class UpdateChecker : IDisposable
{
    private readonly HttpClient _http;

    /// <param name="handler">Sends the request; tests pass a fake. Null for the network.</param>
    public UpdateChecker(HttpMessageHandler? handler = null)
    {
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        // At start the question must not hold anything up for long; a slow network simply means no question.
        _http.Timeout = TimeSpan.FromSeconds(15);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Cantibeam/" + UpdateCheck.Display(CurrentVersion));
    }

    /// <summary>The version that is running.</summary>
    public static Version CurrentVersion { get; } = typeof(UpdateChecker).Assembly.GetName().Version ?? new Version(0, 0);

    /// <summary>Cantibeam's own repository, from Directory.Build.props.</summary>
    public static string RepositoryUrl { get; } =
        typeof(UpdateChecker).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "RepositoryUrl")?.Value ?? string.Empty;

    /// <summary>The newer release, or null when there is none or GitHub could not be asked.</summary>
    public async Task<UpdateInfo?> FindAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await UpdateCheck.FindAsync(_http, RepositoryUrl, CurrentVersion, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            // Offline, a proxy, a firewall: not something to report at every start.
            return null;
        }
    }

    public void Dispose() => _http.Dispose();
}
