using Avalonia.Threading;
using Cantibeam.Core.Diagnostics;

namespace Cantibeam.App.Services;

/// <summary>
/// Catches errors nothing else handled. During a service the projector must stay up, so an error on
/// the UI thread is written to the log and reported in the status line instead of closing Cantibeam.
/// Errors on other threads cannot be stopped from ending the process, but they are logged first.
/// </summary>
public static class ErrorHandling
{
    private static Dispatcher? _dispatcher;

    /// <summary>The log errors are written to; null until <see cref="Install"/>.</summary>
    public static ErrorLog? Log { get; private set; }

    /// <summary>Raised on the UI thread with a message for the user after an error was caught.</summary>
    public static event Action<string>? Reported;

    public static void Install(ErrorLog log, Dispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(dispatcher);
        Uninstall();
        Log = log;
        _dispatcher = dispatcher;
        log.RemoveOld();
        dispatcher.UnhandledException += OnDispatcherException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTask;
        AppDomain.CurrentDomain.UnhandledException += OnDomainException;
    }

    public static void Uninstall()
    {
        if (_dispatcher is not null)
        {
            _dispatcher.UnhandledException -= OnDispatcherException;
        }

        TaskScheduler.UnobservedTaskException -= OnUnobservedTask;
        AppDomain.CurrentDomain.UnhandledException -= OnDomainException;
        _dispatcher = null;
        Log = null;
    }

    private static void OnDispatcherException(object? sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Handle("UI", e.Exception);
        e.Handled = true;
    }

    private static void OnUnobservedTask(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        e.SetObserved();
        Handle("Background task", e.Exception.InnerExceptions.Count == 1 ? e.Exception.InnerException! : e.Exception);
    }

    private static void OnDomainException(object? sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            Log?.Write(e.IsTerminating ? "Fatal" : "Unhandled", ex);
        }
    }

    private static void Handle(string context, Exception exception)
    {
        var written = Log?.Write(context, exception) ?? false;
        var message = written
            ? Loc.F("Something went wrong: {0} Cantibeam kept running. Details are in the log (Help > Open log folder).", exception.Message)
            : Loc.F("Something went wrong: {0} Cantibeam kept running.", exception.Message);
        if (_dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.Post(() => Reported?.Invoke(message));
        }
        else
        {
            Reported?.Invoke(message);
        }
    }
}
