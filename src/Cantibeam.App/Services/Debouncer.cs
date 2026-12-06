namespace Cantibeam.App.Services;

/// <summary>Runs the latest requested action after a quiet period, cancelling superseded runs.</summary>
public sealed class Debouncer(TimeSpan delay) : IDisposable
{
    private CancellationTokenSource? _cts;

    public async Task RunAsync(Func<CancellationToken, Task> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var cts = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _cts, cts);
        if (previous is not null)
        {
            // Not disposed here: the superseded run may still be using its token.
            await previous.CancelAsync();
        }

        try
        {
            await Task.Delay(delay, cts.Token);
            await action(cts.Token);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer request.
        }
    }

    public void Dispose() => Interlocked.Exchange(ref _cts, null)?.Dispose();
}
