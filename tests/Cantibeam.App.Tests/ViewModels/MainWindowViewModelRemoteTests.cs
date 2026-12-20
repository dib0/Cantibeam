using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Cantibeam.App.Services;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Settings;

namespace Cantibeam.App.Tests.ViewModels;

/// <summary>The lyrics page and remote control, and the MCP server, as the main window starts and stops them.</summary>
public sealed class MainWindowViewModelRemoteTests
{
    private static async Task<HttpClient> SignedInAsync(int port, string password)
    {
        // The remote control is served over HTTPS with Cantibeam's own certificate, which a phone accepts once.
        var handler = new HttpClientHandler { CookieContainer = new CookieContainer(), ServerCertificateCustomValidationCallback = (_, _, _, _) => true };
        var client = new HttpClient(handler) { BaseAddress = new Uri($"https://127.0.0.1:{port}/") };
        client.DefaultRequestHeaders.Add("X-Cantibeam", "1");
        var login = await client.PostAsJsonAsync("api/login", new { password }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        return client;
    }

    private static async Task<JsonElement> StateAsync(HttpClient client)
    {
        using var doc = JsonDocument.Parse(await client.GetStringAsync("api/state", TestContext.Current.CancellationToken));
        return doc.RootElement.GetProperty("state").Clone();
    }

    private static Task<HttpResponseMessage> CommandAsync(HttpClient client, string action, int index = -1) =>
        client.PostAsJsonAsync("api/command", new { action, index }, TestContext.Current.CancellationToken);

    [Fact]
    public Task Phones_get_a_live_slide_as_long_as_the_projector_shows_it_and_never_its_notes() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        vm.InsertItem(new PresentationItem(h.Data.File("news.pdf")) { Pages = [TestFiles.Png(h.Data.File("001.png"))], Notes = new Dictionary<int, string> { [1] = "for the operator" } }, 0);
        h.Settings.RemoteEnabled = true;
        h.Settings.RemotePort = FakeAiServer.FreePort();
        h.Settings.RemoteControlPort = FakeAiServer.FreePort();
        await vm.ApplyRemoteSettingsAsync();
        vm.GoLiveCommand.Execute(null);
        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{h.Settings.RemotePort}/") };
        async Task<string?> PictureAsync(bool expected)
        {
            for (var i = 0; ; i++)
            {
                var id = (await StateAsync(client)).GetProperty("picture").GetString();
                if (id is not null == expected || i == 100)
                {
                    return id;
                }

                await Task.Delay(50, TestContext.Current.CancellationToken);
            }
        }

        var id = await PictureAsync(true);
        Assert.NotNull(id);
        Assert.NotEmpty(await client.GetByteArrayAsync($"api/picture?id={id}", TestContext.Current.CancellationToken));
        Assert.DoesNotContain("for the operator", await client.GetStringAsync("api/state", TestContext.Current.CancellationToken), StringComparison.Ordinal);

        vm.LiveControl.IsBlack = true;
        Assert.Null(await PictureAsync(false));
        vm.LiveControl.IsBlack = false;
        Assert.NotNull(await PictureAsync(true));
        h.Settings.LyricsPageShowPictures = false;
        Assert.Null(await PictureAsync(false));
    });

    [Fact]
    public Task Phones_get_every_translation_of_the_live_song() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        var song = new Core.Songs.Song { Title = "Psalm 42", Lyrics = "Verse 1\nZoals het hert\n\nVerse 2\nMijn ziel" };
        song.Translations["English"] = "Verse 1\nAs the deer\n\nVerse 2\nMy soul";
        song.Translations["Deutsch"] = "Verse 1\nWie der Hirsch\n\nVerse 2\nMeine Seele";
        vm.InsertItem(new SongItem(song) { Translation = "English" }, 0);
        vm.InsertItem(new TextItem("Notices", "Coffee"), 1);
        h.Settings.RemoteEnabled = true;
        h.Settings.RemoteHttps = false;
        h.Settings.RemotePort = FakeAiServer.FreePort();
        h.Settings.RemoteControlPort = FakeAiServer.FreePort();
        await vm.ApplyRemoteSettingsAsync();
        vm.SelectedScheduleItem = vm.ScheduleItems[0];
        vm.GoLiveCommand.Execute(null);

        // The lyrics page needs no password.
        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{h.Settings.RemotePort}/") };
        async Task<JsonElement> LiveStateAsync(string title)
        {
            // Published to the phones a few times a second.
            for (var i = 0; ; i++)
            {
                var state = await StateAsync(client);
                if (state.GetProperty("title").GetString() == title || i == 100)
                {
                    return state;
                }

                await Task.Delay(50, TestContext.Current.CancellationToken);
            }
        }

        var state = await LiveStateAsync("Psalm 42");
        Assert.Equal(["Deutsch", "English"], state.GetProperty("translations").EnumerateArray().Select(t => t.GetString()));
        var second = state.GetProperty("slides")[1];
        Assert.Equal(["My soul"], second.GetProperty("translation").EnumerateArray().Select(t => t.GetString()));
        Assert.Equal(["Meine Seele"], second.GetProperty("translations").GetProperty("Deutsch").EnumerateArray().Select(t => t.GetString()));

        // Built once per live song; a song without translations, or another item, has none.
        Assert.Equal(state.GetProperty("translations").GetRawText(), (await StateAsync(client)).GetProperty("translations").GetRawText());
        vm.SelectedScheduleItem = vm.ScheduleItems[1];
        vm.GoLiveCommand.Execute(null);
        state = await LiveStateAsync("Notices");
        Assert.Empty(state.GetProperty("translations").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, state.GetProperty("slides")[0].GetProperty("translations").ValueKind);
    });

    [Fact]
    public Task The_remote_control_drives_the_live_screen() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        vm.InsertItem(new TextItem("First", "Words one\n\nWords two"), 0);
        vm.InsertItem(new TextItem("Second", "Words three"), 1);
        h.Settings.RemoteEnabled = true;
        h.Settings.RemotePort = FakeAiServer.FreePort();
        h.Settings.RemoteControlPort = FakeAiServer.FreePort();
        h.Settings.RemotePasswordHash = RemotePassword.Hash("secret");
        await vm.ApplyRemoteSettingsAsync();
        Assert.StartsWith("Lyrics: http://", vm.RemoteStatus, StringComparison.Ordinal);
        Assert.Contains($"Remote: https://", vm.RemoteStatus, StringComparison.Ordinal);
        Assert.True(File.Exists(h.Data.Paths.RemoteCertificateFile));
        Assert.Contains($":{h.Settings.RemoteControlPort}/remote", vm.RemoteStatus, StringComparison.Ordinal);

        // The same addresses, as QR codes to scan.
        Assert.Contains(vm.PhoneLinks, l => l.Label == "Lyrics:" && l.Address.EndsWith($":{h.Settings.RemotePort}/", StringComparison.Ordinal));
        var remote = vm.PhoneLinks[^1];
        Assert.Equal("Remote:", remote.Label);
        Assert.StartsWith("https://", remote.Address, StringComparison.Ordinal);
        Assert.True(remote.Qr.PixelSize.Width > 100);

        using var client = await SignedInAsync(h.Settings.RemoteControlPort, "secret");
        var state = await StateAsync(client);
        Assert.Equal(-1, state.GetProperty("liveItem").GetInt32());
        Assert.Equal(["Announcement", "Announcement"], state.GetProperty("schedule").EnumerateArray().Select(i => i.GetProperty("kind").GetString()));

        // Commands that need something live are ignored until something is.
        await CommandAsync(client, "next");
        Assert.Null(vm.Live.Item);

        await CommandAsync(client, "item", 0);
        Assert.Equal("First", vm.Live.Item?.Title);
        await CommandAsync(client, "next");
        Assert.Equal(1, vm.Live.SelectedIndex);
        await CommandAsync(client, "previous");
        Assert.Equal(0, vm.Live.SelectedIndex);
        await CommandAsync(client, "slide", 1);
        Assert.Equal(1, vm.Live.SelectedIndex);
        await CommandAsync(client, "slide", 9);
        Assert.Equal(1, vm.Live.SelectedIndex);
        await CommandAsync(client, "black");
        Assert.True(vm.LiveControl.IsBlack);
        await CommandAsync(client, "hide");
        Assert.True(vm.LiveControl.IsTextHidden);
        await CommandAsync(client, "logo");
        Assert.False(vm.LiveControl.IsLogoShown);
        h.Settings.LogoPath = TestFiles.Png(h.Data.File("logo.png"));
        await CommandAsync(client, "logo");
        Assert.True(vm.LiveControl.IsLogoShown);
        await CommandAsync(client, "item", 7);

        // The pages see the state change.
        state = await StateAsync(client);
        Assert.Equal("First", state.GetProperty("title").GetString());
        Assert.Equal(0, state.GetProperty("liveItem").GetInt32());
        Assert.True(state.GetProperty("isLogoShown").GetBoolean());
        Assert.Equal(["Words two"], state.GetProperty("slides")[1].GetProperty("lines").EnumerateArray().Select(l => l.GetString()));

        await CommandAsync(client, "clear");
        Assert.Null(vm.Live.Item);

        // Switched off: the server stops and the status goes.
        h.Settings.RemoteEnabled = false;
        await vm.ApplyRemoteSettingsAsync();
        Assert.Equal(string.Empty, vm.RemoteStatus);
        Assert.Empty(vm.PhoneLinks);
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetStringAsync("api/session", TestContext.Current.CancellationToken));
    });

    [Fact]
    public Task After_the_live_item_is_removed_the_next_item_is_the_one_that_took_its_place() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        h.Settings.ClearLiveOnRemove = false;
        foreach (var (title, at) in new[] { ("One", 0), ("Two", 1), ("Three", 2), ("Four", 3) })
        {
            vm.InsertItem(new TextItem(title, title), at);
        }

        vm.RunCommand(new RemoteCommand("next-item"));
        vm.RunCommand(new RemoteCommand("next-item"));
        vm.RunCommand(new RemoteCommand("next-item"));
        Assert.Equal("Three", vm.Live.Item?.Title);

        // "Three" stays on screen after it is removed; next is "Four", not "One".
        vm.SelectedScheduleItem = vm.ScheduleItems[2];
        vm.RemoveFromScheduleCommand.Execute(null);
        Assert.Equal("Three", vm.Live.Item?.Title);
        vm.RunCommand(new RemoteCommand("next-item"));
        Assert.Equal("Four", vm.Live.Item?.Title);

        // And previous from a removed item is the one before it.
        vm.SelectedScheduleItem = vm.ScheduleItems[2];
        vm.RemoveFromScheduleCommand.Execute(null);
        vm.RunCommand(new RemoteCommand("previous-item"));
        Assert.Equal("Two", vm.Live.Item?.Title);
    });

    [Fact]
    public Task The_control_api_drives_items_sections_and_the_stage_message() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        vm.InsertItem(new SongItem(new Core.Songs.Song { Title = "Psalm 42", Lyrics = "Verse 1\nOne\n\nChorus\nRefrain\n\nVerse 2\nTwo" }), 0);
        vm.InsertItem(new TextItem("Notices", "Coffee"), 1);
        h.Settings.RemoteEnabled = true;
        h.Settings.RemoteHttps = false;
        h.Settings.RemotePort = FakeAiServer.FreePort();
        h.Settings.RemoteControlPort = FakeAiServer.FreePort();
        h.Settings.ControlApiEnabled = true;
        h.Settings.ControlTokenValue = "a-control-token-of-enough-length";
        await vm.ApplyRemoteSettingsAsync();

        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{h.Settings.RemoteControlPort}/") };
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "a-control-token-of-enough-length");
        Task Send(string action, string? text = null) =>
            client.PostAsJsonAsync("api/v1/command", new { action, text }, TestContext.Current.CancellationToken);

        await Send("next-item");
        Assert.Equal("Psalm 42", vm.Live.Item?.Title);
        await Send("section", "C");
        Assert.Equal("Chorus", vm.Live.CurrentSlide?.Label);
        await Send("section", "B");
        Assert.Equal("This song has no section B.", vm.StatusText);
        await Send("next-item");
        Assert.Equal("Notices", vm.Live.Item?.Title);
        await Send("next-item");
        Assert.Equal("Notices", vm.Live.Item?.Title);
        await Send("previous-item");
        Assert.Equal("Psalm 42", vm.Live.Item?.Title);
        await Send("message", "Two minutes");
        Assert.Equal("Two minutes", vm.Stage.Message);
        await Send("message", "  ");
        Assert.Equal("Two minutes", vm.Stage.Message);
        await Send("clear-message");
        Assert.Equal(string.Empty, vm.Stage.Message);

        var state = JsonElement.Parse(await client.GetStringAsync("api/v1/state", TestContext.Current.CancellationToken)).GetProperty("state");
        Assert.Equal("Psalm 42", state.GetProperty("title").GetString());
        Assert.Equal("lyrics", state.GetProperty("stage").GetProperty("layout").GetString());
        Assert.Equal(100, state.GetProperty("stage").GetProperty("textPercent").GetInt32());
    });

    [Fact]
    public Task The_remote_timer_publishes_changes_made_in_the_window() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        h.Settings.RemoteEnabled = true;
        h.Settings.RemotePort = FakeAiServer.FreePort();
        h.Settings.RemoteControlPort = FakeAiServer.FreePort();
        await vm.ApplyRemoteSettingsAsync();
        Assert.DoesNotContain("Remote:", vm.RemoteStatus, StringComparison.Ordinal); // No password: no remote control.
        Assert.All(vm.PhoneLinks, l => Assert.True(l.Label is "Lyrics:" or "Stage view:", l.Label));
        Assert.Contains(vm.PhoneLinks, l => l.Label == "Stage view:" && l.Address.EndsWith($":{h.Settings.RemotePort}/stage", StringComparison.Ordinal));

        // Applying twice restarts the same server and keeps one timer.
        await vm.ApplyRemoteSettingsAsync();
        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{h.Settings.RemotePort}/") };
        vm.InsertItem(new TextItem("Late", "x"), 0);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!(await client.GetStringAsync("api/state", TestContext.Current.CancellationToken)).Contains("Late", StringComparison.Ordinal))
        {
            Assert.True(DateTime.UtcNow < deadline, "The schedule change was not published.");
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        // The stage view page gets the message and when the timers started, and the server's time to count on.
        var page = await client.GetAsync("stage", TestContext.Current.CancellationToken);
        Assert.Contains("/stage.js", await page.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        vm.Stage.MessageDraft = "Two minutes";
        vm.Stage.SendMessageCommand.Execute(null);
        vm.SelectedScheduleItem = vm.ScheduleItems[0];
        vm.GoLiveCommand.Execute(null);
        deadline = DateTime.UtcNow.AddSeconds(10);
        JsonElement stage;
        while (true)
        {
            var response = await client.GetAsync("api/state", TestContext.Current.CancellationToken);
            Assert.NotNull(response.Headers.Date);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            stage = doc.RootElement.GetProperty("state").GetProperty("stage").Clone();
            if (stage.GetProperty("message").GetString() == "Two minutes" && stage.GetProperty("itemStartedAt").ValueKind == JsonValueKind.String)
            {
                break;
            }

            Assert.True(DateTime.UtcNow < deadline, "The stage message was not published.");
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        Assert.True(stage.GetProperty("showClock").GetBoolean());
        Assert.True(Math.Abs((DateTimeOffset.UtcNow - stage.GetProperty("serviceStartedAt").GetDateTimeOffset()).TotalMinutes) < 1);
    });

    [Fact]
    public Task A_port_in_use_is_reported() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        // Another Cantibeam already serving on the port.
        await using var blocker = new RemoteServer(_ => Task.CompletedTask);
        var port = FakeAiServer.FreePort();
        var remotePort = FakeAiServer.FreePort();
        await blocker.StartAsync(port, remotePort, null);
        h.Settings.RemoteEnabled = true;
        h.Settings.RemotePort = port;
        h.Settings.RemoteControlPort = FakeAiServer.FreePort();
        await h.Vm.ApplyRemoteSettingsAsync();
        Assert.Equal(string.Empty, h.Vm.RemoteStatus);
        Assert.StartsWith($"The lyrics page and remote could not start on ports {port} and {h.Settings.RemoteControlPort}", h.Vm.StatusText, StringComparison.Ordinal);
        Assert.Equal(h.Vm.StatusText, Assert.Single(h.Vm.Problems.Entries).Message);

        // The same for the MCP server, which listens on this computer only.
        await using var mcpBlocker = new Cantibeam.Mcp.McpServerHost();
        var mcpPort = FakeAiServer.FreePort();
        var library = new Cantibeam.Mcp.CantibeamLibrary(h.Data.Paths, h.Data.Services.Songs, () => Task.FromResult(h.Data.Services.Bibles), () => h.Settings);
        await mcpBlocker.StartAsync(mcpPort, "0123456789abcdef0123456789abcdef", library);
        h.Settings.McpEnabled = true;
        h.Settings.McpTokenValue = "0123456789abcdef0123456789abcdef";
        h.Settings.McpPort = mcpPort;
        await h.Vm.ApplyMcpSettingsAsync();
        Assert.StartsWith($"The connection for AI assistants could not start on port {mcpPort}", h.Vm.StatusText, StringComparison.Ordinal);
    });

    [Fact]
    public Task The_MCP_server_starts_and_stops_with_the_settings() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var port = FakeAiServer.FreePort();
        using var client = new HttpClient();
        var endpoint = $"http://127.0.0.1:{port}/mcp";

        // Off, or on without a token: nothing listens.
        await h.Vm.ApplyMcpSettingsAsync();
        h.Settings.McpEnabled = true;
        h.Settings.McpPort = port;
        await h.Vm.ApplyMcpSettingsAsync();
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(endpoint, TestContext.Current.CancellationToken));

        h.Settings.McpTokenValue = "0123456789abcdef0123456789abcdef";
        await h.Vm.ApplyMcpSettingsAsync();
        var response = await client.GetAsync(endpoint, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);

        h.Settings.McpEnabled = false;
        await h.Vm.ApplyMcpSettingsAsync();
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(endpoint, TestContext.Current.CancellationToken));
    });
}
