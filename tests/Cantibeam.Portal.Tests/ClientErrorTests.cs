using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using Cantibeam.Core.Songs;
using Cantibeam.Core.Storage;
using Cantibeam.Sync.Client;
using Cantibeam.Sync.Contracts;

namespace Cantibeam.Portal.Tests;

/// <summary>Answers each request with a script, to reach the failures a real portal rarely gives.</summary>
internal sealed class ScriptedHandler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
{
    public List<string> Calls { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Calls.Add(request.Method + " " + request.RequestUri!.AbsolutePath);
        return Task.FromResult(answer(request));
    }

    public static HttpResponseMessage Tokens(int n = 1) =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(new TokenResponseDto("a" + n, "Bearer", 3600, "r" + n), SyncJsonContext.Default.TokenResponseDto) };
}

/// <summary>How the app's portal client and linker deal with failures: each ends as a <see cref="PortalClientException"/> that says what to do.</summary>
public sealed class ClientErrorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (PortalClient Client, MemoryTokens Tokens, ScriptedHandler Handler) Client(Func<HttpRequestMessage, HttpResponseMessage> api)
    {
        var handler = new ScriptedHandler(r => r.RequestUri!.AbsolutePath == "/oauth/token" ? ScriptedHandler.Tokens() : api(r));
        var tokens = new MemoryTokens { RefreshToken = "r0" };
        return (new PortalClient(new HttpClient(handler), new Uri("https://portal.example.org/"), tokens), tokens, handler);
    }

    private static async Task<PortalClientException> FailsAsync(Func<Task> call) => await Assert.ThrowsAsync<PortalClientException>(call);

    [Fact]
    public async Task Api_failures_say_whether_to_retry_link_again_or_give_up()
    {
        var (client, _, _) = Client(_ => new HttpResponseMessage(HttpStatusCode.BadGateway));
        Assert.Equal(PortalFailure.Unreachable, (await FailsAsync(() => client.GetLinkAsync(Ct))).Failure);

        (client, _, _) = Client(_ => new HttpResponseMessage(HttpStatusCode.Conflict) { Content = new StringContent("\"The schedule is being edited.\"") });
        var refused = await FailsAsync(() => client.GetLinkAsync(Ct));
        Assert.Equal((PortalFailure.Changed, "The schedule is being edited."), (refused.Failure, refused.Message));

        (client, _, _) = Client(_ => new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("<html>error page</html>") });
        Assert.Equal("The portal refused the request (400).", (await FailsAsync(() => client.GetLinkAsync(Ct))).Message);

        (client, _, _) = Client(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("not json", Encoding.UTF8, "application/json") });
        Assert.Equal(PortalFailure.Unreachable, (await FailsAsync(() => client.GetLinkAsync(Ct))).Failure);

        (client, _, _) = Client(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("null", Encoding.UTF8, "application/json") });
        Assert.Equal(PortalFailure.Unreachable, (await FailsAsync(() => client.GetLinkAsync(Ct))).Failure);

        (client, _, _) = Client(_ => throw new HttpRequestException("down"));
        Assert.Equal(PortalFailure.Unreachable, (await FailsAsync(() => client.GetLinkAsync(Ct))).Failure);

        (client, _, _) = Client(_ => throw new TaskCanceledException("slow"));
        Assert.Equal("The portal did not answer in time.", (await FailsAsync(() => client.GetLinkAsync(Ct))).Message);
    }

    [Fact]
    public async Task A_refused_access_token_is_renewed_once_then_the_link_counts_as_gone()
    {
        var (client, tokens, handler) = Client(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        Assert.Equal(PortalFailure.Unlinked, (await FailsAsync(() => client.GetLinkAsync(Ct))).Failure);
        Assert.Equal(["POST /oauth/token", "GET /api/v1/link", "POST /oauth/token", "GET /api/v1/link"], handler.Calls);
        Assert.Equal("r1", tokens.RefreshToken);

        // Unlinking still forgets the token when the portal says no.
        await client.UnlinkAsync(Ct);
        Assert.Null(tokens.RefreshToken);
        Assert.False(client.IsLinked);
    }

    [Fact]
    public async Task Standard_presentations_wait_for_a_portal_that_does_not_know_them_yet()
    {
        var root = Directory.CreateTempSubdirectory("cantibeam-oldportal-").FullName;
        try
        {
            using var songs = new SongRepository(Path.Combine(root, "cantibeam.db"));
            await songs.InitialiseAsync(Ct);
            Directory.CreateDirectory(Path.Combine(root, "media", "presentations"));
            await File.WriteAllBytesAsync(Path.Combine(root, "media", "presentations", "Welcome.pptx"), [1, 2], Ct);
            var known = false;
            // An older portal takes the name of a standard presentation for one it cannot use.
            var (client, _, handler) = Client(r => r.Method == HttpMethod.Put
                ? r.RequestUri!.AbsolutePath.Contains("/presentations/", StringComparison.Ordinal) && !known
                    ? new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("{\"title\":\"This file name cannot be used.\"}", Encoding.UTF8, "application/json") }
                    : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[{\"name\":\"x\",\"size\":1,\"sha256\":\"\",\"modified\":\"2026-12-30T00:00:00Z\",\"deleted\":false}]", Encoding.UTF8, "application/json") }
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(r.Method == HttpMethod.Get ? "[]" : "{\"cursor\":0,\"changed\":[],\"deleted\":[],\"uses\":[],\"more\":false}", Encoding.UTF8, "application/json"),
                });
            var engine = new SyncEngine(client, songs, Path.Combine(root, "bibles"), Path.Combine(root, "media"), Path.Combine(root, "sync.json"));

            // The presentation stays here, and the sync does not fail on it; it is offered again at each sync.
            Assert.Equal(0, (await engine.RunAsync(Ct)).FilesUploaded);
            Assert.True(File.Exists(Path.Combine(root, "media", "presentations", "Welcome.pptx")));
            Assert.Equal(0, (await engine.RunAsync(Ct)).FilesUploaded);
            Assert.Equal(2, handler.Calls.Count(c => c.StartsWith("PUT ", StringComparison.Ordinal) && c.EndsWith("/presentations/Welcome.pptx", StringComparison.Ordinal)));

            // Once the portal knows them, it gets the presentation.
            known = true;
            Assert.Equal(1, (await engine.RunAsync(Ct)).FilesUploaded);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Songs_from_an_older_portal_keep_their_book_and_number()
    {
        var root = Directory.CreateTempSubdirectory("cantibeam-oldportal-").FullName;
        try
        {
            using var songs = new SongRepository(Path.Combine(root, "cantibeam.db"));
            await songs.InitialiseAsync(Ct);
            var id = await songs.SaveAsync(new Song { Title = "Heer, wijs mij Uw weg", Lyrics = "Line", SongBook = "Opwekking", SongNumber = "733" }, Ct);
            var song = (await songs.GetAsync(id, Ct))!;
            var newId = Guid.NewGuid();
            var book = string.Empty;
            var minutes = 0;
            // The answers are written out, as an older portal's JSON does not have the two fields at all.
            var (client, _, _) = Client(r => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(!r.RequestUri!.AbsolutePath.EndsWith("/songs", StringComparison.Ordinal)
                    ? r.Method == HttpMethod.Get ? "[]" : "{\"cursor\":0,\"uses\":[],\"more\":false}"
                    : $$"""
                      {"cursor":{{++minutes}},"deleted":[],"more":false,"changed":[
                        {"syncId":"{{song.SyncId}}","title":"Edited {{minutes}}","lyrics":"Line"{{book}},"modified":"{{DateTimeOffset.UtcNow.AddMinutes(minutes):O}}"},
                        {"syncId":"{{newId}}","title":"New","lyrics":"Line","modified":"{{DateTimeOffset.UtcNow.AddMinutes(minutes):O}}"}]}
                      """, Encoding.UTF8, "application/json"),
            });
            var engine = new SyncEngine(client, songs, Path.Combine(root, "bibles"), Path.Combine(root, "media"), Path.Combine(root, "sync.json"));

            await engine.RunAsync(Ct);
            var kept = (await songs.GetAsync(id, Ct))!;
            Assert.Equal(("Edited 1", "Opwekking", "733"), (kept.Title, kept.SongBook, kept.SongNumber));
            Assert.Contains(await songs.GetAllSummariesAsync(Ct), s => s.Title == "New");

            // A portal that knows the fields can still empty them.
            book = ",\"songBook\":\"\",\"songNumber\":\"\"";
            await engine.RunAsync(Ct);
            var cleared = (await songs.GetAsync(id, Ct))!;
            Assert.Equal(("Edited 2", "", ""), (cleared.Title, cleared.SongBook, cleared.SongNumber));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Every_upload_says_what_its_bytes_are()
    {
        // Without a type Android calls the body a web form, and a firewall in front of the portal blocks the picture.
        var types = new List<string?>();
        var (client, _, _) = Client(r =>
        {
            types.Add(r.Content?.Headers.ContentType?.ToString());
            return new HttpResponseMessage(HttpStatusCode.BadRequest);
        });
        var chat = new ChatClient(client);
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2];
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1];
        byte[] webp = [.. "RIFF"u8, 0, 0, 0, 0, .. "WEBP"u8, 1];

        await FailsAsync(() => chat.SetPhotoAsync(jpeg, Ct));
        await FailsAsync(() => chat.SetPhotoAsync(png, Ct));
        await FailsAsync(() => chat.SetPhotoAsync(webp, Ct));
        await FailsAsync(() => chat.SetPhotoAsync([1, 2, 3], Ct));
        await FailsAsync(() => chat.UploadFileAsync(Guid.NewGuid(), [1, 2, 3], Ct));
        await FailsAsync(() => client.UploadFileAsync(LibraryFileKind.Media, "images/a.png", () => new MemoryStream(png), DateTimeOffset.UtcNow, Ct));
        await FailsAsync(() => client.UploadScheduleAsync(() => new MemoryStream([1]), new DateOnly(2027, 1, 3), "Service", Ct));
        await FailsAsync(() => client.ReplaceScheduleAsync(Guid.NewGuid(), 1, () => new MemoryStream([1]), cancellationToken: Ct));

        Assert.Equal(["image/jpeg", "image/png", "image/webp", "application/octet-stream", "application/octet-stream",
            "application/octet-stream", "application/octet-stream", "application/octet-stream"], types);
    }

    [Fact]
    public async Task Token_refresh_failures_are_told_apart()
    {
        async Task<PortalClientException> RefreshFails(Func<HttpResponseMessage> token)
        {
            var handler = new ScriptedHandler(r => r.RequestUri!.AbsolutePath == "/oauth/token" ? token() : new HttpResponseMessage(HttpStatusCode.OK));
            using var client = new PortalClient(new HttpClient(handler), new Uri("https://portal.example.org/"), new MemoryTokens { RefreshToken = "r0" });
            return await FailsAsync(() => client.GetLinkAsync(Ct));
        }

        Assert.Equal(PortalFailure.Unreachable, (await RefreshFails(() => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable))).Failure);
        Assert.Equal(PortalFailure.Unreachable, (await RefreshFails(() => throw new TaskCanceledException("slow"))).Failure);
        Assert.Equal(PortalFailure.Unreachable, (await RefreshFails(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("null", Encoding.UTF8, "application/json") })).Failure);
        Assert.Equal(PortalFailure.Unlinked, (await RefreshFails(() => new HttpResponseMessage(HttpStatusCode.Unauthorized))).Failure);
    }

    [Fact]
    public async Task Exceptions_and_names_are_checked()
    {
        Assert.Equal(PortalFailure.Unreachable, new PortalClientException().Failure);
        Assert.Equal("x", new PortalClientException("x").Message);
        Assert.IsType<IOException>(new PortalClientException("x", new IOException()).InnerException);
        var (client, _, _) = Client(_ => new HttpResponseMessage(HttpStatusCode.OK));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.ListFilesAsync((LibraryFileKind)9, Ct));
        await Assert.ThrowsAsync<ArgumentNullException>(() => client.UploadFileAsync(LibraryFileKind.Bible, "a.xml", null!, DateTimeOffset.UtcNow, Ct));
        Assert.Throws<ArgumentNullException>(() => PortalClient.NormalisePortal(null));
    }

    // Plays a browser that answers the loopback listener with its own query (or other requests first).
    private static async Task<PortalClientException> LinkFailsAsync(Func<Uri, Task> browser, Func<HttpRequestMessage, HttpResponseMessage>? token = null, TimeSpan? timeout = null, string device = "PC")
    {
        var handler = new ScriptedHandler(token ?? (_ => ScriptedHandler.Tokens()));
        var linker = new PortalLinker(new HttpClient(handler), timeout);
        return await FailsAsync(() => linker.LinkAsync(new Uri("https://portal.example.org/"), device, browser, Ct));
    }

    private static Uri Callback(Uri authorize, string query)
    {
        var values = System.Web.HttpUtility.ParseQueryString(authorize.Query);
        return new Uri(values["redirect_uri"] + "?" + query.Replace("{state}", Uri.EscapeDataString(values["state"]!), StringComparison.Ordinal));
    }

    private static async Task GetAsync(Uri uri)
    {
        using var browser = new HttpClient();
        using var _ = await browser.GetAsync(uri, Ct);
    }

    [Fact]
    public async Task Linking_rejects_answers_that_do_not_belong_to_it()
    {
        Assert.Contains("does not belong", (await LinkFailsAsync(a => GetAsync(Callback(a, "code=x&state=forged")))).Message, StringComparison.Ordinal);
        Assert.Contains("server_error", (await LinkFailsAsync(a => GetAsync(Callback(a, "error=server_error&state={state}")))).Message, StringComparison.Ordinal);
        Assert.Contains("no code", (await LinkFailsAsync(a => GetAsync(Callback(a, "state={state}&flag")))).Message, StringComparison.Ordinal);
        Assert.Contains("refused to link (400)", (await LinkFailsAsync(a => GetAsync(Callback(a, "code=x&state={state}")), _ => new HttpResponseMessage(HttpStatusCode.BadRequest))).Message, StringComparison.Ordinal);
        Assert.Equal(PortalFailure.Unreachable, (await LinkFailsAsync(a => GetAsync(Callback(a, "code=x&state={state}")), _ => throw new HttpRequestException("down"))).Failure);
        Assert.Equal(PortalFailure.Unreachable, (await LinkFailsAsync(a => GetAsync(Callback(a, "code=x&state={state}")),
            _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("null", Encoding.UTF8, "application/json") })).Failure);
    }

    [Fact]
    public async Task The_listener_ignores_other_requests_and_gives_up_in_time()
    {
        // A stray request, a connection that sends nothing, then the real answer; a very long device name is cut.
        var handler = new ScriptedHandler(_ => ScriptedHandler.Tokens(7));
        var linker = new PortalLinker(new HttpClient(handler));
        string? device = null;
        var tokens = await linker.LinkAsync(new Uri("https://portal.example.org/"), new string('x', 300), async authorize =>
        {
            device = System.Web.HttpUtility.ParseQueryString(authorize.Query)["device_name"];
            var port = Callback(authorize, string.Empty).Port;
            using var browser = new HttpClient();
            using (var stray = await browser.GetAsync(new Uri($"http://127.0.0.1:{port}/favicon.ico"), Ct))
            {
                Assert.Equal(HttpStatusCode.NotFound, stray.StatusCode);
            }

            using (var silent = new TcpClient())
            {
                await silent.ConnectAsync(IPAddress.Loopback, port, Ct);
            }

            await GetAsync(Callback(authorize, "code=ok&state={state}"));
        }, Ct);
        Assert.Equal("a7", tokens.AccessToken);
        Assert.Equal(100, device!.Length);

        Assert.Equal("No answer from the browser in time.", (await LinkFailsAsync(_ => Task.CompletedTask, timeout: TimeSpan.FromMilliseconds(200))).Message);
    }

    [Fact]
    public async Task The_scheduler_survives_cancellation_and_a_portal_that_is_down()
    {
        var (client, _, _) = Client(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        Assert.Null(await PortalSync.TodaysScheduleAsync(client, DateOnly.FromDateTime(DateTime.Today), Ct));

        var dir = Directory.CreateTempSubdirectory("cantibeam-sync-").FullName;
        try
        {
            using var songs = new Core.Storage.SongRepository(Path.Combine(dir, "songs.db"));
            await songs.InitialiseAsync(Ct);
            var engine = new SyncEngine(client, songs, Path.Combine(dir, "b"), Path.Combine(dir, "m"), Path.Combine(dir, "state.json"));
            var sync = new PortalSync(() => engine);
            using var cancelled = new CancellationTokenSource();
            await cancelled.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sync.SyncNowAsync(cancelled.Token));

            // Cancelled while running (the app closes): not counted as a failure.
            using var closing = new CancellationTokenSource();
            var (slow, _, _) = Client(_ =>
            {
                closing.Cancel();
                throw new OperationCanceledException(closing.Token);
            });
            var stopped = new PortalSync(() => new SyncEngine(slow, songs, Path.Combine(dir, "b"), Path.Combine(dir, "m"), Path.Combine(dir, "state2.json")));
            Assert.Null(await stopped.SyncNowAsync(closing.Token));
            Assert.Equal(SyncStatus.Failed, stopped.Status);
            Assert.Null(stopped.LastError);

            sync.Start();
            await sync.StopAsync();
            await sync.DisposeAsync();
            await stopped.DisposeAsync();
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(dir, recursive: true);
        }

        Assert.Equal(120, PortalSync.SafeFileName(new string('a', 200)).Length);
        Assert.Equal("schedule", PortalSync.SafeFileName(null!));
    }
}
