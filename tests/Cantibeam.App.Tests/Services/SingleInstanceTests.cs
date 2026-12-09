using Cantibeam.App.Services;

namespace Cantibeam.App.Tests.Services;

public sealed class SingleInstanceTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-instance-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public async Task A_second_start_on_the_same_data_hands_its_file_to_the_running_copy()
    {
        var schedule = Path.Combine(_dir, "Sunday.cbschedule");
        await File.WriteAllTextAsync(schedule, "x", TestContext.Current.CancellationToken);
        var received = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var first = SingleInstance.Claim(Path.Combine(_dir, "data"), []);
        Assert.NotNull(first);
        first.Activated += args => received.TrySetResult(args);

        // The second start gets no instance of its own: it only passes its arguments on.
        var relative = Path.GetRelativePath(Environment.CurrentDirectory, schedule);
        Assert.Null(SingleInstance.Claim(Path.Combine(_dir, "data"), [relative, "--flag"]));

        var args = await received.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal([schedule, "--flag"], args);

        // A plain second start (no file) only asks the running copy to come to the front.
        received = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.Null(SingleInstance.Claim(Path.Combine(_dir, "data"), []));
        Assert.Empty(await received.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Another_data_folder_is_another_instance()
    {
        using var first = SingleInstance.Claim(Path.Combine(_dir, "one"), []);
        using var second = SingleInstance.Claim(Path.Combine(_dir, "two"), []);
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotEqual(SingleInstance.NameFor(Path.Combine(_dir, "one")), SingleInstance.NameFor(Path.Combine(_dir, "two")));
        Assert.Equal(SingleInstance.NameFor(Path.Combine(_dir, "one")), SingleInstance.NameFor(Path.Combine(_dir, "one", ".")));
    }

    [Fact]
    public void After_the_running_copy_closes_a_new_start_runs_normally()
    {
        var root = Path.Combine(_dir, "data");
        var first = SingleInstance.Claim(root, []);
        Assert.NotNull(first);
        SingleInstance.Current = first;
        first.Dispose();
        Assert.Null(SingleInstance.Current);

        using var again = SingleInstance.Claim(root, []);
        Assert.NotNull(again);
    }

    [Fact]
    public void A_running_copy_that_does_not_answer_does_not_hang_the_second_start()
    {
        // Holds the name without listening, as a copy that is busy closing would.
        var name = SingleInstance.NameFor(Path.Combine(_dir, "stuck"));
        using var held = new Mutex(initiallyOwned: true, name, out var created);
        Assert.True(created);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Null(SingleInstance.Claim(Path.Combine(_dir, "stuck"), [], TimeSpan.FromMilliseconds(300)));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
        held.ReleaseMutex();
    }
}
