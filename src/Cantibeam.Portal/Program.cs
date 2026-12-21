using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;
using Cantibeam.Portal.Data.MySql;
using Cantibeam.Portal.Infrastructure;

namespace Cantibeam.Portal;

/// <summary>The entry point. Everything is set up in <see cref="PortalApp"/>, so tests build the same application.</summary>
[ExcludeFromCodeCoverage(Justification = "Entry point only.")]
public static class Program
{
    public static async Task Main(string[] args)
    {
        // The MySQL driver throws on a timer thread when the database server answers too slowly while a
        // connection is set up; without this, that ends the process (see DriverHandshakeTimeout). It can be set
        // only once per process, so it lives here and not in PortalApp. Every other unhandled exception still
        // ends the process.
        ILogger? log = null;
        ExceptionHandling.SetUnhandledExceptionHandler(exception =>
        {
            if (!DriverHandshakeTimeout.Is(exception))
            {
                return false;
            }

            const string message = "The database server took too long to set up a connection; the portal keeps running.";
            if (log is null)
            {
                Console.Error.WriteLine(message);
            }
            else
            {
                log.LogWarning("{Message}", message);
            }

            return true;
        });

        if (DatabaseCopyCommand.Matches(args))
        {
            // The same settings as the web site would read (appsettings, environment variables).
            var settings = WebApplication.CreateBuilder().Configuration;
            Environment.ExitCode = await DatabaseCopyCommand.RunAsync(args, settings, Console.Out).ConfigureAwait(false);
            return;
        }

        var app = await PortalApp.BuildAsync(args).ConfigureAwait(false);
        log = app.Logger;
        await app.RunAsync().ConfigureAwait(false);
    }
}
