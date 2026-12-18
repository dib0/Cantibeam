using System.IO.Compression;
using System.Net;
using System.Text.Json;
using Cantibeam.App.Services;

namespace Cantibeam.App.Tests.Services;

/// <summary>A standby computer following a main computer's control API, over real HTTP on free local ports.</summary>
public sealed class StandbyFollowerTests : IAsyncDisposable
{
    private const string Token = "0123456789abcdef0123456789abcdef";
    private readonly RemoteServer _main = new(_ => Task.CompletedTask);
    private readonly int _port = FakeAiServer.FreePort();
    private readonly int _remotePort;
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-standby-").FullName;
    private readonly CancellationTokenSource _beating = new();

    public StandbyFollowerTests()
    {
        do
        {
            _remotePort = FakeAiServer.FreePort();
        }
        while (_remotePort == _port);
    }

    public async ValueTask DisposeAsync()
    {
        await _beating.CancelAsync();
        _beating.Dispose();
        await _main.DisposeAsync();
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // Cleaned up with the temp folder.
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static object Live(string title, int index, int liveItem = 0, long revision = 1, bool black = false) => new
    {
        title,
        index,
        isBlack = black,
        liveItem,
        scheduleRevision = revision,
        slides = new[] { new { label = "Verse 1", lines = new[] { "One" } }, new { label = "Verse 2", lines = new[] { "Two", "lines" } } },
        schedule = new[] { new { title, kind = "Song" } },
    };

    // The main computer's UI thread saying it is alive, as its publish timer does.
    private void KeepBeating(CancellationToken? until = null) => _ = Task.Run(async () =>
    {
        var stop = until ?? _beating.Token;
        while (!stop.IsCancellationRequested && !_beating.IsCancellationRequested)
        {
            _main.Beat();
            try
            {
                await Task.Delay(100, stop);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    });

    private StandbyFollower Follower(string token = Token, double takeoverSeconds = 1.5) =>
        new(new Uri($"http://127.0.0.1:{_remotePort}"), token, null, TimeSpan.FromSeconds(takeoverSeconds), Path.Combine(_dir, "standby", "main.cbschedule"));

    private static async Task WaitFor(Func<bool> condition, string what, int milliseconds = 15000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, $"Waited in vain for {what}.");
            await Task.Delay(50, Ct);
        }
    }

    [Fact]
    public async Task The_main_computer_says_how_long_its_program_was_quiet_and_can_wait_briefly()
    {
        await _main.StartAsync(_port, _remotePort, null, controlToken: Token);
        _main.Publish(Live("Psalm 42", 0));
        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{_remotePort}/") };
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", Token);
        _main.Beat();
        var first = JsonElement.Parse(await client.GetStringAsync("api/v1/state", Ct));
        Assert.True(first.GetProperty("quiet").GetInt64() < 5000);
        Assert.False(first.GetProperty("closing").GetBoolean());

        // wait=1 answers after a second with the same state, not after twenty.
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await client.GetStringAsync($"api/v1/state?v={first.GetProperty("version").GetInt64()}&wait=1", Ct);
        Assert.InRange(watch.ElapsedMilliseconds, 800, 8000);
        Assert.Equal(20, RemoteServer.MaxWaitSeconds);

        // Without a schedule writer there is no schedule; with one, the file it writes.
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("api/v1/schedule", Ct)).StatusCode);
        _main.ScheduleWriter = (stream, ct) => stream.WriteAsync("zip"u8.ToArray(), ct).AsTask();
        Assert.Equal("zip", await client.GetStringAsync("api/v1/schedule", Ct));
        client.DefaultRequestHeaders.Authorization = null;
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("api/v1/schedule", Ct)).StatusCode);

        // Closing on purpose wakes waiting clients with it.
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", Token);
        var version = JsonElement.Parse(await client.GetStringAsync("api/v1/state", Ct)).GetProperty("version").GetInt64();
        var waiting = client.GetStringAsync($"api/v1/state?v={version}", Ct);
        _main.Closing();
        _main.Closing();
        Assert.True(JsonElement.Parse(await waiting).GetProperty("closing").GetBoolean());
    }

    [Fact]
    public async Task A_standby_follows_fetches_the_schedule_and_notices_a_frozen_main_computer()
    {
        await _main.StartAsync(_port, _remotePort, null, controlToken: Token);
        _main.ScheduleWriter = async (stream, ct) =>
        {
            using var zip = new MemoryStream();
            using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
            {
                archive.CreateEntry("schedule.json");
            }

            zip.Position = 0;
            await zip.CopyToAsync(stream, ct);
        };
        _main.Publish(Live("Psalm 42", 1));
        using var freeze = new CancellationTokenSource();
        KeepBeating(freeze.Token);

        using var standby = Follower();
        var states = new List<StandbyState>();
        var schedules = 0;
        var lost = 0;
        var back = 0;
        standby.StateReceived += s =>
        {
            lock (states)
            {
                states.Add(s);
            }
        };
        standby.ScheduleReceived += path =>
        {
            Assert.True(File.Exists(path));
            Interlocked.Increment(ref schedules);
        };
        standby.MainLost += () => Interlocked.Increment(ref lost);
        standby.MainBack += () => Interlocked.Increment(ref back);
        standby.Start();
        standby.Start(); // Once only.

        await WaitFor(() => standby.Status == StandbyStatus.Following && schedules == 1, "following");
        var state = standby.Last!;
        Assert.Equal(("Psalm 42", 1, 0, true), (state.Title, state.Index, state.LiveItem, state.IsLive));
        Assert.Equal(["One"], state.Slides[0].Lines);
        Assert.Equal(["Psalm 42"], state.ScheduleTitles);

        // Changes come through; a changed schedule is fetched again.
        _main.Publish(Live("Psalm 42", 0, revision: 2, black: true));
        await WaitFor(() => standby.Last is { Index: 0, IsBlack: true } && schedules == 2, "the change");

        // The main computer's program freezes: it still answers, but no longer says it is alive.
        await freeze.CancelAsync();
        await WaitFor(() => lost == 1, "the main computer to be taken for lost");
        Assert.Equal(StandbyStatus.MainLost, standby.Status);

        // It comes back.
        KeepBeating();
        await WaitFor(() => back == 1, "the main computer to be back");
        await standby.StopAsync();
        await standby.StopAsync();
        Assert.Equal(1, lost);
    }

    [Fact]
    public async Task A_main_computer_that_closes_on_purpose_or_stops_answering()
    {
        await _main.StartAsync(_port, _remotePort, null, controlToken: Token);
        _main.Publish(Live("Welcome", 0));
        KeepBeating();
        using var standby = Follower();
        var lost = 0;
        standby.MainLost += () => Interlocked.Increment(ref lost);
        standby.Start();
        await WaitFor(() => standby.Status == StandbyStatus.Following, "following");

        // Closed on purpose: not lost, however long it stays away.
        _main.Closing();
        await _main.StopAsync();
        await WaitFor(() => standby.Status == StandbyStatus.MainClosed, "the main computer closed");
        await Task.Delay(2500, Ct);
        Assert.Equal(0, lost);
        await standby.StopAsync();

        // A fresh start that then goes away without a word (a crash, the network cable) is lost.
        await using var again = new RemoteServer(_ => Task.CompletedTask);
        await again.StartAsync(_port, _remotePort, null, controlToken: Token);
        again.Publish(Live("Welcome", 0));
        again.Beat();
        using var second = Follower();
        second.MainLost += () => Interlocked.Increment(ref lost);
        second.Start();
        await WaitFor(() => second.Status == StandbyStatus.Following, "following again");
        await again.StopAsync();
        await WaitFor(() => lost == 1, "the main computer to be taken for lost");
    }

    [Fact]
    public async Task A_wrong_token_is_refused_but_not_taken_for_a_lost_main_computer()
    {
        await _main.StartAsync(_port, _remotePort, null, controlToken: Token);
        KeepBeating();
        using var standby = Follower(token: "not-the-token-not-the-token-1234");
        var lost = 0;
        standby.MainLost += () => Interlocked.Increment(ref lost);
        standby.Start();
        await WaitFor(() => standby.Status == StandbyStatus.Refused, "the refusal");
        Assert.Equal(0, lost);
    }

    [Fact]
    public void The_state_is_read_with_care()
    {
        var state = StandbyState.Parse(JsonElement.Parse("""{ "title": 5, "liveItem": "x", "slides": [ { "lines": [ 1, "two" ] } ], "schedule": [ {} ] }"""));
        Assert.Null(state.Title);
        Assert.Equal(-1, state.LiveItem);
        Assert.False(state.IsLive);
        Assert.Equal(["", "two"], state.Slides[0].Lines);
        Assert.Equal(string.Empty, state.Slides[0].Label);
        Assert.Equal([string.Empty], state.ScheduleTitles);
        Assert.Matches("^[0-9A-F]{64}$", StandbyFollower.Fingerprint(TestCertificate()));
    }

    private static System.Security.Cryptography.X509Certificates.X509Certificate2 TestCertificate()
    {
        using var key = System.Security.Cryptography.ECDsa.Create();
        var request = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=test", key, System.Security.Cryptography.HashAlgorithmName.SHA256);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1));
    }
}
