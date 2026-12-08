using Cantibeam.App.Services;

namespace Cantibeam.App.Tests.Services;

public sealed class DebouncerTests
{
    [Fact]
    public async Task Only_the_last_of_quick_requests_runs()
    {
        using var debouncer = new Debouncer(TimeSpan.FromMilliseconds(50));
        var runs = new List<int>();
        var first = debouncer.RunAsync(_ => { runs.Add(1); return Task.CompletedTask; });
        var second = debouncer.RunAsync(_ => { runs.Add(2); return Task.CompletedTask; });
        await Task.WhenAll(first, second);
        Assert.Equal([2], runs);
    }

    [Fact]
    public async Task A_running_action_sees_its_token_cancelled_by_a_newer_request()
    {
        using var debouncer = new Debouncer(TimeSpan.Zero);
        var started = new TaskCompletionSource();
        var first = debouncer.RunAsync(async token =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
        });
        await started.Task;
        await debouncer.RunAsync(_ => Task.CompletedTask);

        // The superseded run ends quietly instead of failing.
        await first;
        Assert.True(first.IsCompletedSuccessfully);
        await Assert.ThrowsAsync<ArgumentNullException>(() => debouncer.RunAsync(null!));
    }
}
