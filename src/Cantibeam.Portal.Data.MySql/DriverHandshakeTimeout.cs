namespace Cantibeam.Portal.Data.MySql;

/// <summary>
/// Recognises the exception MySql.Data (seen in 26.10.0) throws from a cancellation callback when its connection
/// timeout runs out during the TLS handshake (<c>Ssl.StartSSLAsync</c>). The callback runs on a timer thread, so
/// nothing can catch the exception and it ends the process: one slow answer from the database server took the
/// whole portal down. The host leaves exactly this exception unhandled-but-survived; the connection attempt it
/// belonged to still ends by itself, when the handshake completes or the server closes it.
/// </summary>
public static class DriverHandshakeTimeout
{
    private const string Origin = "MySql.Data.Common.Ssl.";

    /// <summary>
    /// True when <paramref name="exception"/> is that timeout and nothing else: the driver's exception, or the
    /// wrappers a cancellation source puts around it. Any other failure in the same wrapper makes it false.
    /// </summary>
    public static bool Is(Exception? exception) =>
        exception is AggregateException aggregate
        && (FromDriver(aggregate) || (aggregate.InnerExceptions.Count > 0 && aggregate.InnerExceptions.All(Is)));

    private static bool FromDriver(AggregateException exception) =>
        exception.InnerException is IOException
        && exception.StackTrace?.Contains(Origin, StringComparison.Ordinal) == true;
}
