using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace Cantibeam.App.Services;

/// <summary>
/// Keeps one Cantibeam running per data folder. A second start (for example by double-clicking a schedule
/// during a service) hands its arguments to the running copy over a named pipe and exits; the running copy
/// raises <see cref="Activated"/>. The pipe accepts only the same user. Another data folder (a portable copy,
/// or CANTIBEAM_HOME) is another instance, so it can still run next to it.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private const int MaxMessageBytes = 64 * 1024;
    private readonly Mutex _mutex;
    private readonly string _pipeName;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _listener;

    private SingleInstance(Mutex mutex, string pipeName)
    {
        _mutex = mutex;
        _pipeName = pipeName;
        _listener = Task.Run(ListenAsync);
    }

    /// <summary>The instance claimed at startup, if any.</summary>
    public static SingleInstance? Current { get; set; }

    /// <summary>Raised on a pool thread with the arguments of a later start.</summary>
    public event Action<string[]>? Activated;

    /// <summary>The name both copies agree on for a data folder.</summary>
    public static string NameFor(string dataRoot)
    {
        var key = OperatingSystem.IsWindows() ? Path.GetFullPath(dataRoot).ToUpperInvariant() : Path.GetFullPath(dataRoot);
        return "Cantibeam-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..24];
    }

    /// <summary>
    /// Becomes the running instance for <paramref name="dataRoot"/>, or, when one already runs, sends it
    /// <paramref name="args"/> (file paths made absolute) and returns null.
    /// </summary>
    public static SingleInstance? Claim(string dataRoot, string[] args, TimeSpan? sendTimeout = null)
    {
        var name = NameFor(dataRoot);
        var mutex = new Mutex(initiallyOwned: true, name, out var createdNew);
        if (createdNew)
        {
            return new SingleInstance(mutex, name);
        }

        mutex.Dispose();
        Send(name, args, sendTimeout ?? TimeSpan.FromSeconds(5));
        return null;
    }

    private static void Send(string pipeName, string[] args, TimeSpan timeout)
    {
        var message = string.Join('\n', args.Select(a => File.Exists(a) ? Path.GetFullPath(a) : a));
        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect((int)timeout.TotalMilliseconds);
            var bytes = Encoding.UTF8.GetBytes(message);
            client.Write(bytes.AsSpan(0, Math.Min(bytes.Length, MaxMessageBytes)));
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            // The running copy is busy closing or not listening: this start just ends.
        }
    }

    private async Task ListenAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(_pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                using var buffer = new MemoryStream();
                var chunk = new byte[4096];
                int read;
                while (buffer.Length < MaxMessageBytes && (read = await server.ReadAsync(chunk, _stop.Token).ConfigureAwait(false)) > 0)
                {
                    buffer.Write(chunk, 0, read);
                }

                var text = Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)Math.Min(buffer.Length, MaxMessageBytes));
                Activated?.Invoke(text.Length == 0 ? [] : text.Split('\n', StringSplitOptions.RemoveEmptyEntries));
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A client that went away half-way: wait for the next one.
                await Task.Delay(100).ConfigureAwait(false);
            }
        }
    }

    private bool _disposed;

    public void Dispose()
    {
        // Disposed early when restarting, and again when Main ends.
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stop.Cancel();
        try
        {
            _listener.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
            // The listener ended with an error; it is closing anyway.
        }

        try
        {
            _mutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // Released from another thread than the one that took it: closing the handle frees it too.
        }

        _mutex.Dispose();
        _stop.Dispose();
        if (ReferenceEquals(Current, this))
        {
            Current = null;
        }
    }
}
