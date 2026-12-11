using System.Diagnostics.CodeAnalysis;

namespace Cantibeam.Portal;

/// <summary>The entry point. Everything is set up in <see cref="PortalApp"/>, so tests build the same application.</summary>
[ExcludeFromCodeCoverage(Justification = "Entry point only.")]
public static class Program
{
    public static async Task Main(string[] args)
    {
        var app = await PortalApp.BuildAsync(args).ConfigureAwait(false);
        await app.RunAsync().ConfigureAwait(false);
    }
}
