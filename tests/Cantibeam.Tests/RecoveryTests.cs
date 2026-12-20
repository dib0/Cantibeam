using Cantibeam.Core.Recovery;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;

namespace Cantibeam.Tests;

public sealed class RecoveryTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-recovery-").FullName;
    private readonly HashSet<string> _running = new(StringComparer.Ordinal);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string RecoveryDir => Path.Combine(_dir, "recovery");

    private RecoveryStore Store(string session) => new(RecoveryDir, session, id => _running.Contains(id));

    private static Schedule ChangedSchedule(string? path = null)
    {
        var schedule = new Schedule { FilePath = path, IsModified = true };
        schedule.Items.Add(new TextItem("Welcome", "Welcome to our service"));
        schedule.Items.Add(new SongItem(new Song { Id = 7, Title = "Amazing Grace", Lyrics = "Verse 1\nAmazing grace" }));
        return schedule;
    }

    [Fact]
    public async Task An_unsaved_schedule_left_by_a_crash_is_restored_as_changed()
    {
        var ct = TestContext.Current.CancellationToken;
        var original = Path.Combine(_dir, "Sunday.cbschedule");
        using (var crashed = Store("100-1"))
        {
            await crashed.SaveScheduleAsync(ChangedSchedule(original), ct);
            // No Close(): the program stopped here.
        }

        using var next = Store("200-1");
        var session = Assert.Single(next.FindLeftovers());
        Assert.True(session.HasSchedule);
        Assert.False(session.HasSongDraft);
        Assert.Equal("Sunday", session.ScheduleName);
        Assert.Equal(2, session.ItemCount);

        var schedule = await next.LoadScheduleAsync(session, Path.Combine(_dir, "media"), ct);
        Assert.NotNull(schedule);
        Assert.Equal(["Welcome", "Amazing Grace"], schedule.Items.Select(i => i.Title));
        Assert.True(schedule.IsModified);
        Assert.Equal(original, schedule.FilePath);

        next.Discard(session.Id);
        Assert.Empty(next.FindLeftovers());
    }

    /// <summary>A UI thread that is waiting in Close: what is posted to it never runs.</summary>
    private sealed class BusyThread : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
        {
        }
    }

    [Fact]
    public async Task Closing_while_a_copy_is_written_does_not_wait_for_ever()
    {
        for (var i = 0; i < 25; i++)
        {
            var store = Store("300-" + i);
            var previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new BusyThread());
            try
            {
                _ = store.SaveScheduleAsync(ChangedSchedule(), CancellationToken.None);
                _ = store.SaveSongDraftAsync(new Song { Title = "Draft" }, cancellationToken: CancellationToken.None);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
            }

            await Task.Run(store.Close, TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        }

        Assert.Empty(Store("400-1").FindLeftovers());
    }

    [Fact]
    public async Task Nothing_is_left_after_a_save_or_a_normal_close()
    {
        var ct = TestContext.Current.CancellationToken;
        using (var store = Store("100-1"))
        {
            var schedule = ChangedSchedule();
            await store.SaveScheduleAsync(schedule, ct);
            schedule.IsModified = false; // Saved by the user.
            await store.SaveScheduleAsync(schedule, ct);
        }

        Assert.Empty(Store("200-1").FindLeftovers());

        using (var store = Store("101-1"))
        {
            await store.SaveScheduleAsync(ChangedSchedule(), ct);
            await store.SaveSongDraftAsync(new Song { Title = "Draft" }, cancellationToken: ct);
            store.Close();

            // A copy that was still on its way when the program closed is not written any more.
            await store.SaveScheduleAsync(ChangedSchedule(), ct);
            await store.SaveSongDraftAsync(new Song { Title = "Draft" }, cancellationToken: ct);
        }

        Assert.Empty(Store("200-1").FindLeftovers());
        Assert.Empty(Directory.EnumerateFiles(RecoveryDir));
    }

    [Fact]
    public async Task An_empty_schedule_is_not_kept()
    {
        using var store = Store("100-1");
        await store.SaveScheduleAsync(new Schedule { IsModified = true }, TestContext.Current.CancellationToken);
        Assert.Empty(Store("200-1").FindLeftovers());
    }

    [Fact]
    public async Task A_song_being_edited_is_restored_with_its_changes()
    {
        var ct = TestContext.Current.CancellationToken;
        using (var store = Store("100-1"))
        {
            var song = new Song { Id = 12, Title = "Be Thou My Vision", Lyrics = "Verse 1\nBe Thou my vision" };
            song.Translations["Nederlands"] = "Verse 1\nWees Gij mijn visioen";
            await store.SaveSongDraftAsync(song, cancellationToken: ct);
        }

        using var next = Store("200-1");
        var session = Assert.Single(next.FindLeftovers());
        Assert.False(session.HasSchedule);
        Assert.Equal("Be Thou My Vision", session.SongTitle);
        Assert.Null(await next.LoadScheduleAsync(session, _dir, ct));
        var draft = next.LoadSongDraft(session);
        Assert.NotNull(draft);
        Assert.Equal(12, draft.Id);
        Assert.Equal("Verse 1\nWees Gij mijn visioen", draft.Translations["Nederlands"]);

        // Once the editor closes, the copy goes.
        using var editing = Store("300-1");
        await editing.SaveSongDraftAsync(new Song { Title = "x" }, cancellationToken: ct);
        await editing.ClearSongDraftAsync(ct);
        Assert.DoesNotContain(next.FindLeftovers(), s => s.Id == "300-1");
    }

    [Fact]
    public async Task Work_of_another_running_cantibeam_is_left_alone()
    {
        var ct = TestContext.Current.CancellationToken;
        using var other = Store("100-1");
        await other.SaveScheduleAsync(ChangedSchedule(), ct);
        _running.Add("100-1");

        using var me = Store("200-1");
        await me.SaveScheduleAsync(ChangedSchedule(), ct);
        Assert.Empty(me.FindLeftovers()); // Not the other one's, and never my own.
    }

    [Fact]
    public async Task Newest_first_and_damaged_copies_are_cleaned_up()
    {
        var ct = TestContext.Current.CancellationToken;
        using (var older = Store("100-1"))
        {
            await older.SaveScheduleAsync(ChangedSchedule(), ct);
        }

        await Task.Delay(20, ct);
        using (var newer = Store("101-1"))
        {
            await newer.SaveScheduleAsync(ChangedSchedule(), ct);
        }

        await File.WriteAllTextAsync(Path.Combine(RecoveryDir, "102-1.json"), "{ not json", ct);
        await File.WriteAllTextAsync(Path.Combine(RecoveryDir, "notes.txt"), "ignored", ct);

        var sessions = Store("200-1").FindLeftovers();
        Assert.Equal(["101-1", "100-1"], sessions.Select(s => s.Id));
        Assert.False(File.Exists(Path.Combine(RecoveryDir, "102-1.json")));
        Assert.True(File.Exists(Path.Combine(RecoveryDir, "notes.txt")));
    }

    [Fact]
    public void A_missing_folder_has_no_leftovers_and_the_real_session_is_named_after_this_process()
    {
        using var store = new RecoveryStore(Path.Combine(_dir, "none"));
        Assert.Empty(store.FindLeftovers());
        Assert.StartsWith(Environment.ProcessId + "-", store.SessionId, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sessions_of_stopped_processes_are_found_by_default()
    {
        var ct = TestContext.Current.CancellationToken;

        // A process id with a start time that does not match: that process is gone.
        using (var gone = new RecoveryStore(RecoveryDir, $"{Environment.ProcessId}-19990101000000"))
        {
            await gone.SaveScheduleAsync(ChangedSchedule(), ct);
        }

        using (var bad = new RecoveryStore(RecoveryDir, "not-a-process"))
        {
            await bad.SaveSongDraftAsync(new Song { Title = "x" }, cancellationToken: ct);
        }

        using var me = new RecoveryStore(RecoveryDir);
        await me.SaveScheduleAsync(ChangedSchedule(), ct);
        Assert.Equal(2, me.FindLeftovers().Count);
    }
}
