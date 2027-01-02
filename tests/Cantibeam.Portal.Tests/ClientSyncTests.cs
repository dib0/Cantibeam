using System.Net;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;
using Cantibeam.Core.Storage;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services.Planning;
using Cantibeam.Sync.Client;
using Cantibeam.Sync.Contracts;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Cantibeam.Portal.Tests;

/// <summary>Keeps the refresh token in memory.</summary>
internal sealed class MemoryTokens : IPortalTokenStore
{
    public string? RefreshToken { get; set; }

    public int Saves { get; private set; }

    public Task SaveAsync(string? refreshToken, CancellationToken cancellationToken = default)
    {
        RefreshToken = refreshToken;
        Saves++;
        return Task.CompletedTask;
    }
}

/// <summary>One simulated Cantibeam app: its own song database, Bible and media folders, and link.</summary>
internal sealed class FakeApp : IDisposable
{
    public FakeApp(WebFixture web, string name)
    {
        Root = Path.Combine(web.DataDirectory, "app-" + name);
        Directory.CreateDirectory(Root);
        Songs = new SongRepository(Path.Combine(Root, "cantibeam.db"));
        Http = new HttpClient(web.Services.GetRequiredService<IServer>() is TestServer server ? server.CreateHandler() : throw new InvalidOperationException());
        Client = new PortalClient(Http, new Uri("http://localhost/"), Tokens);
        Engine = new SyncEngine(Client, Songs, Bibles, Media, Path.Combine(Root, "portal-sync.json"));
    }

    public string Root { get; }

    public string Bibles => Path.Combine(Root, "bibles");

    public string Media => Path.Combine(Root, "media");

    public SongRepository Songs { get; }

    public HttpClient Http { get; }

    public MemoryTokens Tokens { get; } = new();

    public PortalClient Client { get; }

    public SyncEngine Engine { get; }

    public void Dispose()
    {
        Songs.Dispose();
        Client.Dispose();
        Http.Dispose();
    }
}

public sealed class ClientSyncTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Links an app as the signed-in owner: the "browser" approves on the consent page and follows the redirect to the app's loopback listener.</summary>
    private static async Task LinkAsync(WebFixture web, FakeApp app, string decision = "allow")
    {
        var tokens = await new PortalLinker(app.Http).LinkAsync(new Uri("http://localhost/"), "Beamer PC", async authorize =>
        {
            using var consent = await web.PostFormAsync(authorize.PathAndQuery, "consent", new Dictionary<string, string> { ["Decision"] = decision, ["Device"] = "Beamer PC" });
            using var loopback = new HttpClient();
            using var callback = await loopback.GetAsync(consent.Headers.Location!, Ct);
            Assert.Equal(HttpStatusCode.OK, callback.StatusCode);
        }, Ct);
        await app.Client.AcceptTokensAsync(tokens, Ct);
    }

    [Theory]
    [InlineData("portal.cantibeam.com", "https://portal.cantibeam.com/")]
    [InlineData(" http://192.168.1.10:8080 ", "http://192.168.1.10:8080/")]
    [InlineData("https://example.org/portal", "https://example.org/portal/")]
    [InlineData("ftp://example.org", null)]
    [InlineData("https://example.org/?x=1", null)]
    [InlineData("https://user@example.org/", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Portal_addresses_are_read_as_typed(string? text, string? expected) => Assert.Equal(expected, PortalClient.ParsePortal(text)?.AbsoluteUri);

    [Theory]
    [InlineData("2026-12-13 Advent", "2026-12-13 Advent")]
    [InlineData("a/b\\c:d*e?f\"g<h>i|j", "a_b_c_d_e_f_g_h_i_j")]
    [InlineData("  ...  ", "schedule")]
    [InlineData("Trailing dot.", "Trailing dot")]
    public void Downloaded_schedules_get_safe_names(string name, string expected) => Assert.Equal(expected, PortalSync.SafeFileName(name));

    [Fact]
    public async Task Two_apps_share_songs_usage_and_libraries_through_the_portal()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        using var first = new FakeApp(web, "first");
        using var second = new FakeApp(web, "second");
        await first.Songs.InitialiseAsync(Ct);
        await second.Songs.InitialiseAsync(Ct);
        await LinkAsync(web, first);
        await LinkAsync(web, second);
        Assert.Equal(("St. Example", "Beamer PC"), ((await first.Client.GetLinkAsync(Ct)).OrganisationName, (await first.Client.GetLinkAsync(Ct)).DeviceName));

        // The first app has a song, a use of it, a Bible and a picture.
        var songId = await first.Songs.SaveAsync(new Song { Title = "Great Is Thy Faithfulness", Lyrics = "Great is thy faithfulness", Ccli = "18723" }, Ct);
        var song = (await first.Songs.GetAsync(songId, Ct))!;
        await first.Songs.RecordUseAsync(song, DateTimeOffset.UtcNow, Ct);
        Directory.CreateDirectory(first.Bibles);
        await File.WriteAllTextAsync(Path.Combine(first.Bibles, "kjv.xml"), "<bible/>", Ct);
        Directory.CreateDirectory(Path.Combine(first.Media, "images"));
        await File.WriteAllBytesAsync(Path.Combine(first.Media, "images", "cross.png"), [1, 2, 3], Ct);
        await File.WriteAllTextAsync(Path.Combine(first.Bibles, ".hidden"), "not synced", Ct);

        var sent = await first.Engine.RunAsync(Ct);
        Assert.Equal((1, 1, 2), (sent.SongsSent, sent.UsesSent, sent.FilesUploaded));
        Assert.False(sent.ChangedLocally);

        var received = await second.Engine.RunAsync(Ct);
        Assert.Equal((1, 1, 2), (received.SongsReceived, received.UsesReceived, received.FilesDownloaded));
        Assert.True(received.ChangedLocally);
        Assert.Equal("Great Is Thy Faithfulness", Assert.Single(await second.Songs.GetAllSummariesAsync(Ct)).Title);
        Assert.Equal("<bible/>", await File.ReadAllTextAsync(Path.Combine(second.Bibles, "kjv.xml"), Ct));
        Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(Path.Combine(second.Media, "images", "cross.png"), Ct));

        // Nothing changed: nothing moves.
        Assert.Equal(new SyncReport(0, 0, 0, 0, 0, 0, 0), await second.Engine.RunAsync(Ct));

        // The second app deletes the picture and changes the Bible; the first app follows.
        File.Delete(Path.Combine(second.Media, "images", "cross.png"));
        await File.WriteAllTextAsync(Path.Combine(second.Bibles, "kjv.xml"), "<bible version=\"2\"/>", Ct);
        var changes = await second.Engine.RunAsync(Ct);
        Assert.Equal((1, 1), (changes.FilesDeleted, changes.FilesUploaded));
        var follow = await first.Engine.RunAsync(Ct);
        Assert.Equal((1, 1), (follow.FilesDeleted, follow.FilesDownloaded));
        Assert.False(File.Exists(Path.Combine(first.Media, "images", "cross.png")));
        Assert.Equal("<bible version=\"2\"/>", await File.ReadAllTextAsync(Path.Combine(first.Bibles, "kjv.xml"), Ct));

        // A deleted song reaches the other app too.
        await first.Songs.DeleteAsync(songId, Ct);
        await first.Engine.RunAsync(Ct);
        await second.Engine.RunAsync(Ct);
        Assert.Empty(await second.Songs.GetAllSummariesAsync(Ct));

        // Both changed the same file: the newer one wins, on both.
        await File.WriteAllTextAsync(Path.Combine(first.Bibles, "kjv.xml"), "first", Ct);
        File.SetLastWriteTimeUtc(Path.Combine(first.Bibles, "kjv.xml"), DateTime.UtcNow.AddHours(-1));
        await File.WriteAllTextAsync(Path.Combine(second.Bibles, "kjv.xml"), "second", Ct);
        await second.Engine.RunAsync(Ct);
        await first.Engine.RunAsync(Ct);
        Assert.Equal("second", await File.ReadAllTextAsync(Path.Combine(first.Bibles, "kjv.xml"), Ct));

        // Forgetting the sync state makes the next sync compare everything again, without changes.
        first.Engine.Reset();
        first.Engine.Reset();
        var again = await first.Engine.RunAsync(Ct);
        Assert.Equal(0, again.FilesDownloaded + again.FilesUploaded + again.FilesDeleted);
    }

    [Fact]
    public async Task Standard_presentations_travel_with_the_media_library()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        using var first = new FakeApp(web, "first");
        using var second = new FakeApp(web, "second");
        await first.Songs.InitialiseAsync(Ct);
        await second.Songs.InitialiseAsync(Ct);
        await LinkAsync(web, first);
        await LinkAsync(web, second);

        // Kept on one computer: the portal and the other computer get it.
        Directory.CreateDirectory(Path.Combine(first.Media, "presentations"));
        await File.WriteAllBytesAsync(Path.Combine(first.Media, "presentations", "Welcome.pptx"), [1, 2], Ct);
        Assert.Equal(1, (await first.Engine.RunAsync(Ct)).FilesUploaded);
        Assert.Equal(1, (await second.Engine.RunAsync(Ct)).FilesDownloaded);
        Assert.Equal([1, 2], await File.ReadAllBytesAsync(Path.Combine(second.Media, "presentations", "Welcome.pptx"), Ct));

        // Replaced on the portal: both computers get the new file.
        var owner = await OwnerAsync(web);
        await using (var scope = web.Services.CreateAsyncScope())
        {
            var library = scope.ServiceProvider.GetRequiredService<Services.Library.LibraryService>();
            Assert.Equal("presentations/Welcome.pptx", Assert.Single(await library.ListPresentationsAsync(owner.Id, Ct)).Name);
            await library.ReplacePresentationAsync(owner.Id, "presentations/Welcome.pptx", "Welcome 2027.pptx", new MemoryStream([7, 8, 9]), Ct);
        }

        Assert.Equal(1, (await first.Engine.RunAsync(Ct)).FilesDownloaded);
        Assert.Equal(1, (await second.Engine.RunAsync(Ct)).FilesDownloaded);
        Assert.Equal([7, 8, 9], await File.ReadAllBytesAsync(Path.Combine(first.Media, "presentations", "Welcome.pptx"), Ct));
        Assert.Equal([7, 8, 9], await File.ReadAllBytesAsync(Path.Combine(second.Media, "presentations", "Welcome.pptx"), Ct));
    }

    [Fact]
    public async Task The_scheduler_reports_its_status_and_notices_a_removed_link()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        using var app = new FakeApp(web, "one");
        await app.Songs.InitialiseAsync(Ct);
        SyncEngine? engine = null;
        await using var sync = new PortalSync(() => engine);
        var statuses = new List<SyncStatus>();
        var unlinked = 0;
        sync.StatusChanged += (_, _) => statuses.Add(sync.Status);
        sync.Unlinked += (_, _) => unlinked++;
        SyncReport? libraryChange = null;
        sync.LibraryChanged += (_, report) => libraryChange = report;

        Assert.Null(await sync.SyncNowAsync(Ct));
        Assert.Equal(SyncStatus.NotLinked, sync.Status);

        await LinkAsync(web, app);
        engine = app.Engine;
        await web.Services.CreateAsyncScope().ServiceProvider.GetRequiredService<Services.Library.SongLibraryService>()
            .SaveAsync((await OwnerAsync(web)).Id, new Song { Title = "From the portal" }, Ct);
        Assert.NotNull(await sync.SyncNowAsync(Ct));
        Assert.Equal(SyncStatus.Synced, sync.Status);
        Assert.NotNull(sync.LastSynced);
        Assert.Equal(1, libraryChange!.SongsReceived);
        Assert.Contains(SyncStatus.Syncing, statuses);

        // A broken local database: the sync fails and says why.
        Directory.CreateDirectory(Path.Combine(app.Root, "portal-sync.json.tmp"));
        Assert.Null(await sync.SyncNowAsync(Ct));
        Assert.Equal(SyncStatus.Failed, sync.Status);
        Assert.NotNull(sync.LastError);
        Directory.Delete(Path.Combine(app.Root, "portal-sync.json.tmp"));

        // The loop syncs at once when started.
        sync.Start();
        for (var i = 0; i < 100 && sync.Status != SyncStatus.Synced; i++)
        {
            await Task.Delay(20, Ct);
        }

        sync.Stop();
        Assert.Equal(SyncStatus.Synced, sync.Status);

        // The owner unlinks the app on the portal: the next sync notices and the token is forgotten.
        await using (var scope = web.Services.CreateAsyncScope())
        {
            var links = scope.ServiceProvider.GetRequiredService<Services.Sync.AppLinkService>();
            var owner = await OwnerAsync(web);
            await links.RemoveAsync(owner.Id, (await links.ListAsync(owner.Id, Ct)).Single().Id, Ct);
        }

        using var fresh = new PortalClient(app.Http, new Uri("http://localhost/"), app.Tokens);
        var unlinkedClient = await Assert.ThrowsAsync<PortalClientException>(() => fresh.GetLinkAsync(Ct));
        Assert.Equal(PortalFailure.Unlinked, unlinkedClient.Failure);
        Assert.Null(app.Tokens.RefreshToken);
        Assert.False(app.Client.IsLinked);
        Assert.Null(await sync.SyncNowAsync(Ct));
        Assert.Equal(SyncStatus.NotLinked, sync.Status);
        Assert.Equal(1, unlinked);
    }

    [Fact]
    public async Task Schedules_are_found_downloaded_and_sent()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        using var app = new FakeApp(web, "one");
        Assert.Null(await PortalSync.TodaysScheduleAsync(app.Client, DateOnly.FromDateTime(DateTime.Today), Ct));
        Assert.Null(await PortalSync.TodaysScheduleAsync(null, DateOnly.FromDateTime(DateTime.Today), Ct));
        await LinkAsync(web, app);

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var owner = await OwnerAsync(web);
        await using (var scope = web.Services.CreateAsyncScope())
        {
            var schedules = scope.ServiceProvider.GetRequiredService<ScheduleService>();
            await schedules.CreateAsync(owner.Id, today, "Still a draft", cancellationToken: Ct);
            Assert.Null(await PortalSync.TodaysScheduleAsync(app.Client, today, Ct));
            await schedules.CreateAsync(owner.Id, today, "Morning: service", ScheduleStatus.Final, Ct);
        }

        var found = await PortalSync.TodaysScheduleAsync(app.Client, today, Ct);
        Assert.Equal("Morning: service", found!.Title);
        Assert.Equal(2, (await app.Client.ListSchedulesAsync(today, today, includeDrafts: true, Ct)).Count);

        var folder = Path.Combine(app.Root, "Downloads");
        var reports = new List<DownloadProgress>();
        var path = await PortalSync.DownloadScheduleAsync(app.Client, found, folder, new Reports(reports), Ct);

        // The progress starts at nothing and ends at the whole file, whose size the portal says up front.
        var size = new FileInfo(path).Length;
        Assert.Equal(new DownloadProgress(0, size), reports[0]);
        Assert.Equal(new DownloadProgress(size, size), reports[^1]);
        Assert.Equal($"{today:yyyy-MM-dd} Morning_ service.cbschedule", Path.GetFileName(path));
        var second = await PortalSync.DownloadScheduleAsync(app.Client, found, folder, cancellationToken: Ct);
        Assert.EndsWith(" (2).cbschedule", second, StringComparison.Ordinal);
        Assert.NotNull(await ScheduleFile.LoadAsync(path, Path.Combine(app.Root, "embedded"), Ct));

        var sent = await app.Client.UploadScheduleAsync(() => File.OpenRead(path), today.AddDays(7), "Sent from the app", Ct);
        Assert.Equal(ScheduleStatus.Draft, sent.Status);
        var refused = await Assert.ThrowsAsync<PortalClientException>(() => app.Client.UploadScheduleAsync(() => new MemoryStream([1]), today, "Junk", Ct));
        Assert.Equal(PortalFailure.Refused, refused.Failure);

        // Changes made in the app go back over the schedule; an outdated version is refused as changed.
        // It is ready there, so the portal first says so, with a status of its own; with the agreement it becomes a draft.
        var ready = await Assert.ThrowsAsync<PortalClientException>(() => app.Client.ReplaceScheduleAsync(found.Id, found.Version, () => File.OpenRead(path), cancellationToken: Ct));
        Assert.Equal((PortalFailure.Refused, PortalClient.ReadyStatus, "This schedule is ready on the portal. Put it back to draft there first."), (ready.Failure, ready.Status, ready.Message));
        var back = await app.Client.ReplaceScheduleAsync(found.Id, found.Version, () => File.OpenRead(path), reopen: true, Ct);
        Assert.Equal((found.Id, found.Version + 1, ScheduleStatus.Draft), (back.Id, back.Version, back.Status));
        var stale = await Assert.ThrowsAsync<PortalClientException>(() => app.Client.ReplaceScheduleAsync(found.Id, found.Version, () => File.OpenRead(path), cancellationToken: Ct));
        Assert.Equal(PortalFailure.Changed, stale.Failure);

        // Library calls with names the portal would refuse never leave the app.
        await Assert.ThrowsAsync<ArgumentException>(() => app.Client.DeleteFileAsync(LibraryFileKind.Bible, "../x", Ct));
        Assert.False(await app.Client.DeleteFileAsync(LibraryFileKind.Bible, "missing.xml", Ct));

        await app.Client.UnlinkAsync(Ct);
        Assert.False(app.Client.IsLinked);
        await app.Client.UnlinkAsync(Ct);
    }

    [Fact]
    public async Task Linking_can_be_declined_and_fails_cleanly_without_a_portal()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        using var app = new FakeApp(web, "one");
        var declined = await Assert.ThrowsAsync<PortalClientException>(() => LinkAsync(web, app, "deny"));
        Assert.Contains("cancelled", declined.Message, StringComparison.Ordinal);
        Assert.False(app.Client.IsLinked);
        var notLinked = await Assert.ThrowsAsync<PortalClientException>(() => app.Client.GetLinkAsync(Ct));
        Assert.Equal(PortalFailure.Unlinked, notLinked.Failure);

        // No browser could be opened: the error comes through and nothing keeps listening.
        await Assert.ThrowsAsync<InvalidOperationException>(() => new PortalLinker(app.Http).LinkAsync(new Uri("http://localhost/"), " ", _ => throw new InvalidOperationException("no browser"), Ct));

        // Nothing listens on this port: the portal cannot be reached.
        using var nowhere = new HttpClient();
        using var offline = new PortalClient(nowhere, new Uri("http://127.0.0.1:9/"), new MemoryTokens { RefreshToken = "x" });
        Assert.Equal(PortalFailure.Unreachable, (await Assert.ThrowsAsync<PortalClientException>(() => offline.GetLinkAsync(Ct))).Failure);
        Assert.Throws<ArgumentException>(() => PortalClient.NormalisePortal(new Uri("ftp://example.org/")));
        Assert.Throws<ArgumentException>(() => new PortalClient(nowhere, new Uri("https://example.org/?q=1"), new MemoryTokens()));
    }

    // Not Progress<T>, which reports later on another thread.
    private sealed class Reports(List<DownloadProgress> list) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => list.Add(value);
    }

    private static async Task<PortalUser> OwnerAsync(WebFixture web)
    {
        await using var scope = web.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<PortalUser>>().FindByEmailAsync("olivia@example.org"))!;
    }
}
