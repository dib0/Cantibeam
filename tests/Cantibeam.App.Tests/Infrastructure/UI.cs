using Avalonia.Headless;
using Avalonia.Threading;

namespace Cantibeam.App.Tests;

/// <summary>
/// Runs test bodies on the headless Avalonia UI thread, as the program runs on its UI thread. All tests share one
/// application and dispatcher (see <see cref="TestApp"/>); xUnit still runs test classes in parallel, so their
/// bodies interleave on that thread at each await. Tests that change process-wide state use the
/// <see cref="SerialTests"/>.
/// </summary>
internal static class UI
{
    private static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.GetOrStartForAssembly(typeof(UI).Assembly);

    public static Task Run(Action test) => Session.Dispatch(test, TestContext.Current.CancellationToken);

    public static Task Run(Func<Task> test) => Session.Dispatch(async () =>
    {
        await test();
        return true;
    }, TestContext.Current.CancellationToken);

    /// <summary>Lets the dispatcher run posted work (bindings, layout, posted callbacks).</summary>
    public static void Pump() => Dispatcher.UIThread.RunJobs();

    /// <summary>Waits, while the UI thread keeps running, until <paramref name="condition"/> holds.</summary>
    public static async Task WaitFor(Func<bool> condition, int timeoutMs = 10000, string? what = null)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Timed out waiting" + (what is null ? "." : ": " + what));
            }

            await Task.Delay(10, TestContext.Current.CancellationToken);

            // A test outside UI.Run waits on another thread; the UI thread does its own work then.
            if (Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.RunJobs();
            }
        }
    }
}

/// <summary>Tests that change process-wide state (the interface language) run alone, after the parallel ones.</summary>
[CollectionDefinition(nameof(SerialTests), DisableParallelization = true)]
public sealed class SerialTests;
