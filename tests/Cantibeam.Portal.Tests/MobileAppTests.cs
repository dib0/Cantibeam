using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Bunit;
using Cantibeam.Core.Songs;
using Cantibeam.Mobile.Ui.Layout;
using Cantibeam.Mobile.Ui.Pages;
using Cantibeam.Mobile.Ui.Services;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services.Library;
using Cantibeam.Portal.Services.Organisations;
using Cantibeam.Portal.Services.Planning;
using Cantibeam.Portal.Services.Security;
using Cantibeam.Portal.Services.Sync;
using Cantibeam.Sync.Client;
using Cantibeam.Sync.Contracts;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Cantibeam.Portal.Tests;

/// <summary>
/// A phone for the app's pages: its protected storage is a dictionary, and its browser answers the portal's consent
/// page as the signed-in member would.
/// </summary>
internal sealed class TestPhone(WebFixture web) : IMobilePlatform
{
    public Dictionary<string, string> Stored { get; } = new(StringComparer.Ordinal);

    public List<Uri> Opened { get; } = [];

    /// <summary>What the member chooses on the consent page; null closes the browser instead.</summary>
    public string? Decision { get; set; } = "allow";

    public string DeviceName => "Test phone";

    public string Language { get; set; } = "en";

    public async Task<Uri?> SignInAsync(Uri address, Uri callback, CancellationToken cancellationToken = default)
    {
        if (Decision is null)
        {
            return null;
        }

        using var answer = await web.PostFormAsync(address.PathAndQuery, "consent", new Dictionary<string, string> { ["Decision"] = Decision, ["Device"] = DeviceName });
        return answer.Headers.Location;
    }

    public Task OpenAsync(Uri address)
    {
        Opened.Add(address);
        return Task.CompletedTask;
    }

    /// <summary>What the person chooses when the app asks for a file or a photo; null chooses none.</summary>
    public PickedFile? File { get; set; }

    public byte[]? Photo { get; set; }

    /// <summary>The files the app handed to the phone.</summary>
    public List<PickedFile> Saved { get; } = [];

    public Task<PickedFile?> PickFileAsync() => Task.FromResult(File);

    public Task<byte[]?> PickPhotoAsync() => Task.FromResult(Photo);

    /// <summary>The links the app handed to the phone's other apps, with what it called them.</summary>
    public List<(string Title, Uri Address)> SharedLinks { get; } = [];

    public Task ShareLinkAsync(string title, Uri address)
    {
        SharedLinks.Add((title, address));
        return Task.CompletedTask;
    }

    public Task SaveFileAsync(string name, string contentType, byte[] data)
    {
        Saved.Add(new PickedFile(name, contentType, data));
        return Task.CompletedTask;
    }

    /// <summary>Whether the person lets the app show notifications.</summary>
    public bool Allow { get; set; } = true;

    /// <summary>The notifications the app showed.</summary>
    public List<MobileNotice> Notices { get; } = [];

    /// <summary>True while the phone checks for news with the app closed.</summary>
    public bool Watching { get; private set; }

    private string? _route;

    public event Action? RouteRequested;

    public Task<bool> AllowNotificationsAsync() => Task.FromResult(Allow);

    public void Notify(MobileNotice notice)
    {
        lock (Notices)
        {
            Notices.Add(notice);
        }
    }

    public void WatchForNews(bool enabled) => Watching = enabled;

    public string? TakeRoute() => Interlocked.Exchange(ref _route, null);

    /// <summary>The person taps a notification.</summary>
    public void Tap(string route)
    {
        _route = route;
        RouteRequested?.Invoke();
    }

    private readonly List<PickedFile> _shared = [];
    private int _sharedCount;

    public IReadOnlyList<PickedFile> TakeSharedFiles()
    {
        PickedFile[] taken = [.. _shared];
        _shared.Clear();
        return taken;
    }

    /// <summary>The person shares one or more files with Cantibeam from another app.</summary>
    public void ShareWithCantibeam(params PickedFile[] files)
    {
        _shared.AddRange(files);
        Tap($"{IMobilePlatform.ShareRoute}?n={++_sharedCount}");
    }

    /// <summary>True while the app keeps the screen on.</summary>
    public bool ScreenKeptOn { get; private set; }

    public void KeepScreenOn(bool awake) => ScreenKeptOn = awake;

    /// <summary>The files the app keeps in its own folder.</summary>
    public Dictionary<string, string> Files { get; } = new(StringComparer.Ordinal);

    public Task<string?> ReadFileAsync(string name) => Task.FromResult(Files.GetValueOrDefault(name));

    public Task WriteFileAsync(string name, string? text)
    {
        if (text is null)
        {
            Files.Remove(name);
        }
        else
        {
            Files[name] = text;
        }

        return Task.CompletedTask;
    }

    /// <summary>The phone's clock, as the app lock reads it.</summary>
    public ShiftedClock Clock { get; } = new();

    /// <summary>True when the phone has a fingerprint or face set up.</summary>
    public bool HasBiometrics { get; set; }

    /// <summary>Whether the phone recognises the person who holds it.</summary>
    public bool Recognised { get; set; } = true;

    /// <summary>How often the app asked for a fingerprint or face.</summary>
    public int BiometricPrompts { get; private set; }

    public Task<bool> CanUseBiometricsAsync() => Task.FromResult(HasBiometrics);

    public Task<bool> BiometricAsync(string title, string cancel)
    {
        BiometricPrompts++;
        return Task.FromResult(HasBiometrics && Recognised);
    }

    public event Action? LeftApp;

    public event Action? CameBack;

    /// <summary>The person goes to another app, and comes back after <paramref name="away"/>.</summary>
    public void LeaveFor(TimeSpan away)
    {
        LeftApp?.Invoke();
        Clock.Advance(away);
        CameBack?.Invoke();
    }

    public Task<string?> ReadAsync(string key) => Task.FromResult(Stored.GetValueOrDefault(key));

    public Task WriteAsync(string key, string? value)
    {
        if (value is null)
        {
            Stored.Remove(key);
        }
        else
        {
            Stored[key] = value;
        }

        return Task.CompletedTask;
    }
}

/// <summary>The pages of the mobile app, used as on a phone (rendered with bUnit) against a real portal.</summary>
public sealed partial class MobileAppTests
{
    private const string Portal = "http://localhost";

    private static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    /// <summary>The app on a phone: its pages, session and texts, talking to <paramref name="web"/>.</summary>
    private static (BunitContext App, TestPhone Phone, MobileSession Session) AppOn(WebFixture web, TestPhone? phone = null, Func<HttpMessageHandler, HttpMessageHandler>? through = null)
    {
        phone ??= new TestPhone(web);
        var app = new BunitContext();
        app.JSInterop.Mode = JSRuntimeMode.Loose;
        var server = ((TestServer)web.Services.GetRequiredService<IServer>()).CreateHandler();
        app.Services.AddSingleton(new HttpClient(through?.Invoke(server) ?? server));
        app.Services.AddSingleton<IMobilePlatform>(phone);
        app.Services.AddSingleton<MobileText>();
        app.Services.AddSingleton<MobileSession>();
        app.Services.AddSingleton<ChatSession>();
        app.Services.AddSingleton<MobileNews>();
        app.Services.AddSingleton<RemoteControl>();
        app.Services.AddSingleton<TimeProvider>(phone.Clock);
        app.Services.AddSingleton<AppLock>();
        return (app, phone, app.Services.GetRequiredService<MobileSession>());
    }

    /// <summary>The app, linked for the registered owner.</summary>
    private static async Task<(BunitContext App, TestPhone Phone, MobileSession Session)> LinkedAsync(WebFixture web)
    {
        await web.RegisterAsync();
        var (app, phone, session) = AppOn(web);
        await session.StartAsync();
        await session.LinkAsync(Portal, Ct);
        return (app, phone, session);
    }

    private static async Task<PortalUser> OwnerAsync(WebFixture web)
    {
        await using var scope = web.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<PortalUser>>().FindByEmailAsync("olivia@example.org"))!;
    }

    private static async Task<T> WithAsync<TService, T>(WebFixture web, Func<TService, Task<T>> work)
        where TService : notnull
    {
        await using var scope = web.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<TService>());
    }

    private static Task<Guid> AddSongAsync(WebFixture web, Guid owner) => WithAsync<SongLibraryService, Guid>(web, s => s.SaveAsync(owner, new Song
    {
        Title = "Amazing Grace", Author = "John Newton", Ccli = "22025", SongBook = "Hymns", SongNumber = "12", Key = "G", Capo = "2",
        Copyright = "Public domain", Notes = "Start quietly",
        Lyrics = "Verse 1\nG       C\nAmazing grace, how sweet the sound\nthat saved a wretch like me\n\nVerse 2\nTwas grace that taught my heart to fear",
        Translations = new Dictionary<string, string>(StringComparer.Ordinal) { ["Nederlands"] = "Genade, zo oneindig groot" },
    }, Ct));

    private static IElement Button(IRenderedComponent<IComponent> page, string text) =>
        page.FindAll("button").First(b => b.TextContent.Trim() == text);

    // A field may only just have appeared (after choosing what to add, say): it is looked for until it is there.
    private static void Set(IRenderedComponent<IComponent> page, string field, string value) =>
        page.WaitForAssertion(() => page.Find(field).Change(value), TimeSpan.FromSeconds(20));

    private static void Click(IRenderedComponent<IComponent> page, string text) => page.WaitForAssertion(() => Button(page, text).Click());

    private static void Wait(IRenderedComponent<IComponent> page, string text) =>
        page.WaitForAssertion(() => Assert.Contains(text, page.Markup, StringComparison.Ordinal), TimeSpan.FromSeconds(20));

    private static string Address(BunitContext app) => app.Services.GetRequiredService<NavigationManager>().Uri;

    private static void WaitAt(BunitContext app, IRenderedComponent<IComponent> page, string ending) =>
        page.WaitForAssertion(() => Assert.EndsWith(ending, Address(app), StringComparison.Ordinal), TimeSpan.FromSeconds(20));

    [Fact]
    public async Task The_welcome_page_links_the_phone_and_remembers_it()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        var (app, phone, session) = AppOn(web);
        await using var _ = app;

        // Not linked: every page leads to the welcome page, and no menu is shown.
        var home = app.Render<Home>();
        WaitAt(app, home, "/welcome");
        Assert.DoesNotContain("tabs", app.Render<MainLayout>().Markup, StringComparison.Ordinal);

        var welcome = app.Render<Welcome>();
        Assert.Equal(MobileSession.DefaultPortal, welcome.Find("#portal").GetAttribute("value"));

        // No address, and a browser that was closed: each says what went wrong and nothing is linked.
        Set(welcome, "#portal", " ");
        await welcome.Find("form").SubmitAsync();
        Wait(welcome, "Enter the address of your portal");
        phone.Decision = null;
        Set(welcome, "#portal", Portal);
        await welcome.Find("form").SubmitAsync();
        Wait(welcome, "Linking was cancelled in the browser.");
        phone.Decision = "deny";
        await welcome.Find("form").SubmitAsync();
        welcome.WaitForAssertion(() => Assert.NotNull(welcome.Find(".alert-error")), TimeSpan.FromSeconds(20));
        Assert.False(session.IsLinked);
        Assert.Empty(phone.Stored);

        phone.Decision = "allow";
        await welcome.Find("form").SubmitAsync();
        welcome.WaitForAssertion(() => Assert.True(session.IsLinked), TimeSpan.FromSeconds(20));
        WaitAt(app, welcome, "/");
        Assert.Equal(Portal, phone.Stored["cantibeam.portal"]);
        Assert.False(string.IsNullOrEmpty(phone.Stored["cantibeam.refresh"]));
        Assert.Contains("tabs", app.Render<MainLayout>().Markup, StringComparison.Ordinal);

        // The app is started again: the stored link is used, and the welcome page passes on to the overview.
        var (again, _, later) = AppOn(web, phone);
        await using var __ = again;
        var overview = again.Render<Home>();
        Wait(overview, "Hello Olivia Owner");
        Assert.True(later.IsLinked);
        Assert.Equal("St. Example", later.Profile!.OrganisationName);
        again.Render<Welcome>();
        Assert.EndsWith("/", Address(again), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_overview_and_the_schedules_page_show_and_make_schedules()
    {
        await using var web = await WebFixture.CreateAsync();
        var (app, _, _) = await LinkedAsync(web);
        await using var _1 = app;

        var home = app.Render<Home>();
        Wait(home, "No schedules planned yet.");
        Assert.Contains("No tasks given to you yet.", home.Markup, StringComparison.Ordinal);
        Assert.Contains("No unread notes.", home.Markup, StringComparison.Ordinal);

        var schedules = app.Render<Schedules>();
        Wait(schedules, "Show earlier schedules");
        Click(schedules, "New");
        Set(schedules, "#new-date", string.Empty);
        await schedules.Find("form").SubmitAsync();
        Wait(schedules, "Choose a date.");
        var day = DateOnly.FromDateTime(DateTime.Today).AddDays(2);
        Set(schedules, "#new-date", day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        Set(schedules, "#new-title", "Morning service");
        await schedules.Find("form").SubmitAsync();
        schedules.WaitForAssertion(() => Assert.Contains("/schedules/", Address(app), StringComparison.Ordinal), TimeSpan.FromSeconds(20));
        var id = Guid.Parse(Address(app)[(Address(app).LastIndexOf('/') + 1)..]);

        // An earlier one too: hidden until asked for, then newest first.
        var owner = await OwnerAsync(web);
        await WithAsync<ScheduleService, Guid>(web, s => s.CreateAsync(owner.Id, DateOnly.FromDateTime(DateTime.Today).AddDays(-7), "Last week", cancellationToken: Ct));
        var list = app.Render<Schedules>();
        Wait(list, "Morning service");
        Assert.DoesNotContain("Last week", list.Markup, StringComparison.Ordinal);
        Assert.Contains("Draft", list.Markup, StringComparison.Ordinal);
        Click(list, "Show earlier schedules");
        Wait(list, "Last week");
        Assert.True(list.Markup.IndexOf("Morning service", StringComparison.Ordinal) < list.Markup.IndexOf("Last week", StringComparison.Ordinal));
        Click(list, "Hide earlier schedules");
        list.WaitForAssertion(() => Assert.DoesNotContain("Last week", list.Markup, StringComparison.Ordinal), TimeSpan.FromSeconds(20));

        var filled = app.Render<Home>();
        Wait(filled, "Morning service");
        Assert.Contains($"schedules/{id}", filled.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Standard_presentations_are_made_and_added_on_the_schedule_page()
    {
        await using var web = await WebFixture.CreateAsync();
        var (app, _, session) = await LinkedAsync(web);
        await using var _1 = app;
        var id = (await session.Client!.CreateScheduleAsync(new NewScheduleRequest(new DateOnly(2027, 3, 7), "Morning service"), Ct)).Id;
        await session.Client.AddFileAsync(id, "Collection.pdf", "application/pdf", [1, 2], Ct);

        var page = app.Render<Schedule>(p => p.Add(s => s.Id, id));
        Wait(page, "Collection.pdf");
        Set(page, "#add-kind", "presentation");
        Wait(page, "There are no standard presentations yet.");

        // The presentation that was shared to this schedule is kept for later services.
        page.WaitForAssertion(() => page.FindAll(".item-head")[0].Click());
        Click(page, "Save as a standard presentation");
        Wait(page, "Saved as a standard presentation.");
        page.WaitForAssertion(() => Assert.NotNull(page.Find("#standard-presentations")));
        page.WaitForAssertion(() => Assert.DoesNotContain(page.FindAll("button"), b => b.TextContent.Trim() == "Save as a standard presentation"));

        // And added again from the list.
        Click(page, "Add");
        Wait(page, "Added to the schedule.");
        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll(".item-head").Count));
        Assert.Equal(["Collection.pdf"], (await session.Client.ChoicesAsync(Ct)).Presentations);
    }

    [Fact]
    public async Task A_schedule_is_planned_on_its_page()
    {
        await using var web = await WebFixture.CreateAsync();
        var (app, phone, session) = await LinkedAsync(web);
        await using var _1 = app;
        var owner = await OwnerAsync(web);
        var grace = await AddSongAsync(web, owner.Id);
        await WithAsync<LibraryService, object?>(web, async l =>
        {
            await l.UploadAsync(owner.Id, LibraryFileKind.Bible, "Test.xml", new MemoryStream(System.Text.Encoding.UTF8.GetBytes(TestBibles.Xml)), Ct);
            return null;
        });
        var id = (await session.Client!.CreateScheduleAsync(new NewScheduleRequest(new DateOnly(2027, 3, 7), "Morning service"), Ct)).Id;

        var page = app.Render<Schedule>(p => p.Add(s => s.Id, id));
        Wait(page, "This schedule is empty.");
        Assert.Contains("No tasks given yet.", page.Markup, StringComparison.Ordinal);
        Assert.Contains("do not pick it up yet", page.Markup, StringComparison.Ordinal);

        // A song, found as on the songs page, with the verses to sing.
        Set(page, "#add-kind", "song");
        await page.Find("#add-song").InputAsync(new ChangeEventArgs { Value = "nothing like this" });
        Wait(page, "No songs found.");
        await page.Find("#add-song").InputAsync(new ChangeEventArgs { Value = "amazing" });
        Wait(page, "Hymns 12");
        Set(page, "#add-verses", "1");
        Click(page, "Add");
        Wait(page, "Added to the schedule.");
        Wait(page, "Amazing Grace: 1");

        Set(page, "#add-kind", "bible");
        Set(page, "#add-reference", "Nowhere 99");
        Click(page, "Add");
        Wait(page, "was not found in Test Bible");
        Set(page, "#add-reference", "John 3:16-17");
        Click(page, "Add");
        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll("li.item").Count), TimeSpan.FromSeconds(20));

        Set(page, "#add-kind", "text");
        Set(page, "#add-title", "Welcome");
        Set(page, "#add-text", "Welcome everyone");
        Click(page, "Add");
        page.WaitForAssertion(() => Assert.Equal(3, page.FindAll("li.item").Count), TimeSpan.FromSeconds(20));
        Set(page, "#add-kind", "countdown");
        Set(page, "#add-minutes", "10");
        Click(page, "Add");
        page.WaitForAssertion(() => Assert.Equal(4, page.FindAll("li.item").Count), TimeSpan.FromSeconds(20));
        Set(page, "#add-kind", "overview");
        Click(page, "Add");
        page.WaitForAssertion(() => Assert.Equal(5, page.FindAll("li.item").Count), TimeSpan.FromSeconds(20));
        Assert.Equal(["Song", "Bible passage", "Announcement", "Countdown", "Order of service"], page.FindAll(".item-kind").Select(k => k.TextContent));

        // Opening the song shows its words; the chords only when asked for.
        // The click may still be on its way when the next line runs, on a slow machine: wait for what it shows.
        page.FindAll(".item-head")[0].Click();
        Wait(page, "Amazing grace, how sweet the sound");
        Assert.Contains("key G", page.Markup, StringComparison.Ordinal);
        Assert.Empty(page.FindAll(".chord-line"));
        Click(page, "With chords");
        page.WaitForAssertion(() => Assert.Single(page.FindAll(".chord-line")), TimeSpan.FromSeconds(20));
        Click(page, "Without chords");
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(".chord-line")), TimeSpan.FromSeconds(20));
        Assert.Contains($"songs/{grace}", page.Markup, StringComparison.Ordinal);

        // Down and up again, then the passage is read and removed after asking.
        page.Find("button[aria-label='Move down']").Click();
        page.WaitForAssertion(() => Assert.Equal("Bible passage", page.FindAll(".item-kind")[0].TextContent), TimeSpan.FromSeconds(20));
        page.WaitForAssertion(() => page.Find("button[aria-label='Move up']").Click());
        page.WaitForAssertion(() => Assert.Equal("Song", page.FindAll(".item-kind")[0].TextContent), TimeSpan.FromSeconds(20));
        page.WaitForAssertion(() => page.FindAll(".item-head")[1].Click());
        Wait(page, "For God so loved the world");
        Click(page, "Remove");
        Click(page, "Cancel");
        Click(page, "Remove");
        Click(page, "Yes, remove");
        page.WaitForAssertion(() => Assert.Equal(4, page.FindAll("li.item").Count), TimeSpan.FromSeconds(20));

        // Date and title, and the status.
        Click(page, "Date and title");
        Set(page, "#edit-title", " ");
        await page.Find("#edit-title").Closest("form")!.SubmitAsync();
        Wait(page, "Enter a date and a title.");
        Set(page, "#edit-date", "2027-03-14");
        Set(page, "#edit-title", "Evening service");
        await page.Find("#edit-title").Closest("form")!.SubmitAsync();
        Wait(page, "Evening service");
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("#edit-title")), TimeSpan.FromSeconds(20));
        Click(page, "Mark as ready");
        Wait(page, "Back to draft");
        Assert.Contains("badge-ready", page.Markup, StringComparison.Ordinal);

        // Ready is final: nothing to move, remove, add or rename, and the page says how to change it after all.
        Wait(page, "A ready schedule cannot be changed. Choose Back to draft first.");
        page.WaitForAssertion(() => page.FindAll(".item-head")[0].Click());
        Wait(page, "Open the song");
        Assert.Empty(page.FindAll("button[aria-label='Move up'], button[aria-label='Move down'], #add-kind"));
        Assert.DoesNotContain(page.FindAll("button"), b => b.TextContent.Trim() is "Remove" or "Date and title");

        // Going back to draft asks first, because the schedule was ready already.
        Click(page, "Back to draft");
        Wait(page, "This schedule was ready already.");
        Click(page, "Cancel");
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("#reopen")), TimeSpan.FromSeconds(20));
        Assert.Contains("badge-ready", page.Markup, StringComparison.Ordinal);
        Click(page, "Back to draft");
        Click(page, "Yes, back to draft");
        Wait(page, "Mark as ready");
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("#add-kind")), TimeSpan.FromSeconds(20));

        // Who does what: a member, and someone without an account.
        Set(page, "#role-task", "Sound");
        Set(page, "#role-member", owner.Id.ToString());
        await page.Find("#role-task").Closest("form")!.SubmitAsync();
        Wait(page, "(you)");
        Set(page, "#role-task", "Reader");
        Set(page, "#role-member", string.Empty);
        Set(page, "#role-name", "Guest Reader");
        await page.Find("#role-task").Closest("form")!.SubmitAsync();
        Wait(page, "Guest Reader");
        page.WaitForAssertion(() => page.Find("button[aria-label='Remove the task Reader']").Click());
        page.WaitForAssertion(() => Assert.DoesNotContain("Guest Reader", page.Markup, StringComparison.Ordinal), TimeSpan.FromSeconds(20));

        // Notes on the schedule.
        await page.Find("#comment-text").Closest("form")!.SubmitAsync();
        page.WaitForAssertion(() => Assert.NotNull(page.Find(".alert-error")), TimeSpan.FromSeconds(20));
        Set(page, "#comment-text", "Shall we sing verse 2 as well?");
        await page.Find("#comment-text").Closest("form")!.SubmitAsync();
        Wait(page, "The note was added.");
        Wait(page, "Shall we sing verse 2 as well?");
        Click(page, "Delete");
        Wait(page, "No notes on this schedule yet.");

        // The portal's own page of this schedule opens in the browser.
        Click(page, "Open on the portal");
        page.WaitForAssertion(() => Assert.Equal(new Uri($"{Portal}/schedules/{id}"), Assert.Single(phone.Opened)));

        // Sharing: the first time makes the read-only link, and the phone lets the person choose the app to send it
        // with. A second time hands over the same link, so the one that was sent keeps working.
        Assert.DoesNotContain("Stop sharing", page.Markup, StringComparison.Ordinal);
        Click(page, "Share the link");
        page.WaitForAssertion(() => Assert.Single(phone.SharedLinks), TimeSpan.FromSeconds(20));
        var shared = phone.SharedLinks[0];
        Assert.StartsWith($"{Portal}/share/{id}/", shared.Address.AbsoluteUri, StringComparison.Ordinal);
        Assert.NotNull(await WithAsync<SharingService, SharedSchedule?>(web, s => s.GetSharedAsync(id, shared.Address.Segments[^1], Ct)));
        Wait(page, "Stop sharing");
        Click(page, "Share the link");
        page.WaitForAssertion(() => Assert.Equal(2, phone.SharedLinks.Count), TimeSpan.FromSeconds(20));
        Assert.Equal(shared, phone.SharedLinks[1]);

        // Stopping ends the link at once.
        Click(page, "Stop sharing");
        Wait(page, "The link no longer works.");
        Assert.DoesNotContain("Stop sharing", page.Markup, StringComparison.Ordinal);
        Assert.Null(await WithAsync<SharingService, SharedSchedule?>(web, s => s.GetSharedAsync(id, shared.Address.Segments[^1], Ct)));

        // Someone edits it on the portal: the page says who, and a change is refused with the reason.
        var mark = await AddMemberAsync(web, owner);
        await WithAsync<ScheduleService, LockResult>(web, s => s.AcquireLockAsync(mark.Id, id, Ct));
        var locked = app.Render<Schedule>(p => p.Add(s => s.Id, id));
        Wait(locked, "Mark Member is editing this schedule on the portal.");
        Click(locked, "Mark as ready");
        Wait(locked, "Someone else is editing this schedule.");
        Click(locked, "Date and title");
        Set(locked, "#edit-title", "Mine now");
        await locked.Find("#edit-title").Closest("form")!.SubmitAsync();
        Wait(locked, "Mark Member is editing this schedule. Try again later.");

        // A schedule that is gone says so, with the way back.
        var gone = app.Render<Schedule>(p => p.Add(s => s.Id, Guid.NewGuid()));
        Wait(gone, "Back to the schedules");
        Assert.NotNull(gone.Find(".alert-error"));
    }

    private static async Task<PortalUser> AddMemberAsync(WebFixture web, PortalUser owner)
    {
        await WithAsync<MemberService, object?>(web, async m =>
        {
            await m.InviteAsync(owner.Id, "mark@example.org", token => new Uri("https://portal.test/invite/" + token), Ct);
            return null;
        });
        var (user, errors) = await WithAsync<MemberService, (PortalUser?, IReadOnlyList<string>)>(web,
            async m => await m.AcceptInvitationAsync(web.Mail.LastToken(), "Mark Member", "another good password", Ct));
        Assert.Empty(errors);
        return user!;
    }

    [Fact]
    public async Task Songs_are_found_and_read_and_their_use_is_counted()
    {
        await using var web = await WebFixture.CreateAsync();
        var (app, phone, _) = await LinkedAsync(web);
        await using var _1 = app;
        var owner = await OwnerAsync(web);

        var empty = app.Render<Songs>();
        Wait(empty, "No songs found.");
        var none = app.Render<Statistics>();
        Wait(none, "No songs were used in this period.");

        var grace = await AddSongAsync(web, owner.Id);
        // A church computer noted that the song was sung.
        await WithAsync<AppLinkService, object?>(web, async links =>
        {
            var verifier = new string('d', 50);
            var code = await links.CreateCodeAsync(owner.Id, "Church PC", "http://127.0.0.1:5000/callback", Secrets.PkceChallenge(verifier), Ct);
            var tokens = await links.ExchangeCodeAsync(code, verifier, "http://127.0.0.1:5000/callback", SyncApi.DesktopClientId, Ct);
            var computer = (await links.AuthenticateAsync(tokens.AccessToken, Ct))!;
            await WithAsync<SyncService, object?>(web, async sync =>
            {
                await sync.SyncUsageAsync(computer, new UsageSyncRequest(0, [new SongUseDto(Guid.NewGuid(), grace, "Amazing Grace", "John Newton", "22025", string.Empty, DateTimeOffset.UtcNow.AddDays(-3))]), Ct);
                return null;
            });
            return null;
        });

        var songs = app.Render<Songs>();
        Wait(songs, "Amazing Grace");
        Assert.Contains("Hymns 12 · John Newton · last used", songs.Markup, StringComparison.Ordinal);
        await songs.Find("#song-search").InputAsync(new ChangeEventArgs { Value = "zzz" });
        Wait(songs, "No songs found.");
        // Typing on: only the last question is asked.
        var early = songs.Find("#song-search").InputAsync(new ChangeEventArgs { Value = "ama" });
        await songs.Find("#song-search").InputAsync(new ChangeEventArgs { Value = "amazing" });
        await early;
        Wait(songs, "Amazing Grace");

        var song = app.Render<SongView>(p => p.Add(s => s.Id, grace));
        Wait(song, "Twas grace that taught my heart to fear");
        foreach (var fact in new[] { "Hymns 12", "John Newton", "capo 2", "22025", "Nederlands", "Start quietly", "Public domain" })
        {
            Assert.Contains(fact, song.Markup, StringComparison.Ordinal);
        }

        Assert.Empty(song.FindAll(".chord-line"));
        Click(song, "With chords");
        Assert.Equal("G       C", Assert.Single(song.FindAll(".chord-line")).TextContent);
        Assert.NotEmpty(song.FindAll(".lyric-line.mono"));

        // A musician reads the chords in their own key, with their capo, as numbers, in two columns.
        Assert.Contains("Key G", song.Find(".sheet-key-name").TextContent, StringComparison.Ordinal);
        song.Find("button[aria-label='A semitone higher']").Click();
        song.WaitForAssertion(() => Assert.Equal("Ab      Db", song.Find(".chord-line").TextContent));
        song.Find("button[aria-label='A semitone higher']").Click();
        song.WaitForAssertion(() => Assert.Equal("A       D", song.Find(".chord-line").TextContent));
        Assert.Contains("Key A", song.Find(".sheet-key-name").TextContent, StringComparison.Ordinal);
        song.Find("select[aria-label='Capo']").Change("2");
        song.WaitForAssertion(() => Assert.Equal("G       C", song.Find(".chord-line").TextContent));
        Assert.Contains("With the capo on fret 2 you play in G.", song.Markup, StringComparison.Ordinal);
        Assert.Contains("Key A", song.Find(".sheet-key-name").TextContent, StringComparison.Ordinal);
        song.Find("button[aria-label='A semitone lower']").Click();
        song.WaitForAssertion(() => Assert.Equal("Gb      B", song.Find(".chord-line").TextContent));
        Click(song, "Numbers");
        song.WaitForAssertion(() => Assert.Equal("1       4", song.Find(".chord-line").TextContent));
        Assert.DoesNotContain("With the capo", song.Markup, StringComparison.Ordinal);
        Assert.Empty(song.FindAll(".two-columns"));
        Click(song, "Two columns");
        song.WaitForAssertion(() => Assert.Single(song.FindAll(".two-columns")));
        Assert.Equal("true", song.FindAll(".sheet-bar button").Single(b => b.TextContent.Trim() == "Numbers").GetAttribute("aria-pressed"));

        // The phone remembers it: key and capo for this song, numbers and columns for every song.
        var later = app.Render<SongView>(p => p.Add(s => s.Id, grace));
        Wait(later, "Twas grace that taught my heart to fear");
        Click(later, "With chords");
        later.WaitForAssertion(() => Assert.Equal("1       4", later.Find(".chord-line").TextContent));
        Assert.Contains("Key Ab", later.Find(".sheet-key-name").TextContent, StringComparison.Ordinal);
        Assert.Equal("2", later.Find("select[aria-label='Capo']").GetAttribute("value"));
        Click(later, "Numbers");
        later.WaitForAssertion(() => Assert.Equal("Gb      B", later.Find(".chord-line").TextContent));
        Click(later, "Without chords");
        later.WaitForAssertion(() => Assert.Empty(later.FindAll(".sheet-bar")));
        Assert.Empty(later.FindAll(".two-columns"));
        Assert.Empty(later.FindAll(".listen"));

        // Links to listen open in the phone's browser; two of one site are told apart.
        await WithAsync<SongLibraryService, Guid>(web, async s =>
        {
            var stored = await s.GetAsync(owner.Id, grace, Ct);
            stored.Links = "https://youtu.be/abc\nhttps://open.spotify.com/track/1\nhttps://www.youtube.com/watch?v=def";
            return await s.SaveAsync(owner.Id, stored, Ct);
        });
        var linked = app.Render<SongView>(p => p.Add(s => s.Id, grace));
        Wait(linked, "Twas grace that taught my heart to fear");
        Assert.Equal(["YouTube", "Spotify", "YouTube 2"], linked.FindAll(".listen button").Select(b => b.TextContent));
        linked.FindAll(".listen button")[2].Click();
        Assert.Equal("https://www.youtube.com/watch?v=def", phone.Opened[^1].AbsoluteUri);

        var missing = app.Render<SongView>(p => p.Add(s => s.Id, Guid.NewGuid()));
        Wait(missing, "Back to the songs");

        var usage = app.Render<Statistics>();
        Wait(usage, "1 uses of 1 songs.");
        Assert.Contains("CCLI 22025", usage.Markup, StringComparison.Ordinal);
        Assert.Equal("1×", usage.Find(".count").TextContent);
        // A period that ends before it starts is refused with the portal's reason.
        var first = DateOnly.ParseExact(usage.Find("#usage-from").GetAttribute("value")!, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        Set(usage, "#usage-to", first.AddDays(-1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        await usage.Find("form").SubmitAsync();
        Wait(usage, "The last day must not be before the first day.");
    }

    [Fact]
    public async Task Notes_are_written_read_and_deleted()
    {
        await using var web = await WebFixture.CreateAsync();
        var (app, _, session) = await LinkedAsync(web);
        await using var _1 = app;
        var owner = await OwnerAsync(web);
        var mark = await AddMemberAsync(web, owner);
        using var marks = await FakePhone.LinkedAsync(web, mark.Id);
        var schedule = await marks.Client.CreateScheduleAsync(new NewScheduleRequest(new DateOnly(2027, 3, 7), "Morning service"), Ct);
        await marks.Client.SendNoteAsync(new NewNoteRequest(owner.Id, "Can you check the order?", schedule.Id), Ct);

        var home = app.Render<Home>();
        Wait(home, "Can you check the order?");

        var notes = app.Render<Notes>();
        Wait(notes, "From Mark Member");
        Assert.NotNull(notes.Find(".note-unread"));
        Assert.Contains($"schedules/{schedule.Id}", notes.Markup, StringComparison.Ordinal);
        Click(notes, "Mark as read");
        notes.WaitForAssertion(() => Assert.Empty(notes.FindAll(".note-unread")), TimeSpan.FromSeconds(20));

        Click(notes, "New");
        // The other member comes first; the member themself is marked.
        Assert.Equal(mark.Id.ToString(), notes.Find("#note-to").GetAttribute("value"));
        Assert.Contains("Olivia Owner (you)", notes.Markup, StringComparison.Ordinal);
        await notes.Find("form").SubmitAsync();
        notes.WaitForAssertion(() => Assert.NotNull(notes.Find(".alert-error")), TimeSpan.FromSeconds(20));
        Set(notes, "#note-text", "I will, tonight.");
        await notes.Find("form").SubmitAsync();
        Wait(notes, "The note was sent.");
        Wait(notes, "To Mark Member");
        Assert.Empty(notes.FindAll("form"));
        Assert.Contains("I will, tonight.", Assert.Single(await marks.Client.NotesAsync(Ct), n => n.ToMe).Text, StringComparison.Ordinal);

        notes.WaitForAssertion(() => notes.FindAll("button").First(b => b.TextContent.Trim() == "Delete").Click());
        Click(notes, "Cancel");
        notes.WaitForAssertion(() => notes.FindAll("button").First(b => b.TextContent.Trim() == "Delete").Click());
        Click(notes, "Yes, delete");
        notes.WaitForAssertion(() => Assert.Single(notes.FindAll("li.note")), TimeSpan.FromSeconds(20));
        Assert.NotNull(session.Profile);
    }

    [Fact]
    public async Task The_app_follows_the_members_language_and_signs_out()
    {
        await using var web = await WebFixture.CreateAsync();
        var (app, phone, session) = await LinkedAsync(web);
        await using var _1 = app;
        var owner = await OwnerAsync(web);
        var text = app.Services.GetRequiredService<MobileText>();
        var layout = app.Render<MainLayout>();
        Assert.Contains("Schedules", layout.Markup, StringComparison.Ordinal);

        // The language set on the portal becomes the app's, at once and the next time it starts.
        await WithAsync<MemberService, object?>(web, async m =>
        {
            await m.UpdateProfileAsync(owner.Id, "Olivia Owner", "nl", null, Ct);
            return null;
        });
        var more = app.Render<More>();
        Wait(more, "Liedstatistieken");
        Assert.Equal(("nl", "nl"), (text.Language, phone.Stored["cantibeam.language"]));
        layout.WaitForAssertion(() => Assert.Contains("Liturgieën", layout.Markup, StringComparison.Ordinal));
        Assert.Contains("Olivia Owner", more.Markup, StringComparison.Ordinal);
        Assert.Contains("St. Example · " + Portal, more.Markup, StringComparison.Ordinal);
        Assert.Matches(@"Cantibeam \d{4}\.\d+", more.Markup);

        // The portal's own pages open in the phone's browser.
        await more.FindAll("button.row")[0].ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        await more.FindAll("button.row")[1].ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        Assert.Equal([new Uri(Portal + "/"), new Uri(Portal + "/privacy")], phone.Opened);

        // A refusal comes from the portal in the member's language and is shown as it is.
        var notes = app.Render<Notes>();
        Click(notes, "Nieuw");
        await notes.Find("form").SubmitAsync();
        notes.WaitForAssertion(() => Assert.Equal(Cantibeam.Portal.Services.PortalText.T("nl", "Write something in the note."), notes.Find(".alert-error").TextContent), TimeSpan.FromSeconds(20));

        Click(more, "Uitloggen");
        Click(more, "Annuleren");
        Click(more, "Uitloggen");
        Click(more, "Ja, uitloggen");
        WaitAt(app, more, "/welcome");
        Assert.False(session.IsLinked);
        Assert.Null(session.Profile);
        Assert.False(phone.Stored.ContainsKey("cantibeam.refresh"));
        Assert.Equal(Portal, phone.Stored["cantibeam.portal"]);
        Assert.Empty(await WithAsync<AppLinkService, IReadOnlyList<AppLinkView>>(web, l => l.ListAsync(owner.Id, Ct)));
        Assert.Null(session.PortalPage("privacy"));
    }

    [Fact]
    public async Task A_link_removed_on_the_portal_leads_back_to_the_welcome_page()
    {
        await using var web = await WebFixture.CreateAsync();
        var (app, phone, session) = await LinkedAsync(web);
        await using var _1 = app;
        var owner = await OwnerAsync(web);
        var home = app.Render<Home>();
        Wait(home, "Hello Olivia Owner");

        await WithAsync<AppLinkService, object?>(web, async l =>
        {
            await l.RemoveAsync(owner.Id, (await l.ListAsync(owner.Id, Ct)).Single().Id, Ct);
            return null;
        });
        var schedules = app.Render<Schedules>();
        WaitAt(app, schedules, "/welcome");
        Assert.False(session.IsLinked);
        Assert.False(phone.Stored.ContainsKey("cantibeam.refresh"));

        // Signing out works on the phone also when the portal no longer knows it.
        await session.SignOutAsync(Ct);
        Assert.False(session.IsLinked);
    }

    [Fact]
    public async Task A_portal_that_cannot_be_reached_is_reported_and_can_be_tried_again()
    {
        await using var web = await WebFixture.CreateAsync();
        var (linked, phone, _) = await LinkedAsync(web);
        await linked.DisposeAsync();

        // The same phone, with a network that fails.
        var app = new BunitContext();
        await using var _1 = app;
        app.JSInterop.Mode = JSRuntimeMode.Loose;
        var network = new Unreachable();
        app.Services.AddSingleton(new HttpClient(network));
        app.Services.AddSingleton<IMobilePlatform>(phone);
        app.Services.AddSingleton<MobileText>();
        app.Services.AddSingleton<MobileSession>();
        app.Services.AddSingleton<ChatSession>();
        app.Services.AddSingleton<MobileNews>();
        app.Services.AddSingleton<AppLock>();
        var home = app.Render<Home>();
        Wait(home, "The portal could not be reached.");
        Click(home, "Try again");
        home.WaitForAssertion(() => Assert.True(network.Calls >= 2), TimeSpan.FromSeconds(20));
        Assert.True(app.Services.GetRequiredService<MobileSession>().IsLinked);

        // A check for news that cannot reach the portal shows nothing and tries again later.
        phone.Stored["cantibeam.notify"] = "1";
        Assert.Empty(await app.Services.GetRequiredService<MobileNews>().CheckAsync(Ct));

        // Signing out still forgets the link on the phone.
        await app.Services.GetRequiredService<MobileSession>().SignOutAsync(Ct);
        Assert.False(phone.Stored.ContainsKey("cantibeam.refresh"));
        Assert.False(phone.Stored.ContainsKey("cantibeam.notify"));
    }

    private sealed class Unreachable : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            throw new HttpRequestException("No network.");
        }
    }

    [Fact]
    public void Texts_follow_the_language_and_fall_back_to_english()
    {
        var text = new MobileText();
        var changes = 0;
        text.Changed += () => changes++;
        Assert.Equal(("en", "Schedules"), (text.Language, text.T("Schedules")));
        text.Use("nl-NL");
        Assert.Equal(("nl", "Liturgieën", 1), (text.Language, text.T("Schedules"), changes));
        Assert.Equal("Hallo Olivia", text.F("Hello {0}", "Olivia"));
        Assert.Equal("Not a text of the app", text.T("Not a text of the app"));
        text.Use("nl");
        Assert.Equal(1, changes);
        // A language the app does not have, or none at all: English.
        text.Use("pt");
        Assert.Equal(("en", 2), (text.Language, changes));
        text.Use(null);
        text.Use("x");
        Assert.Equal(("en", 2), (text.Language, changes));
        Assert.Empty(MobileText.Catalogue("en"));
    }

    [Fact]
    public async Task The_phone_language_is_used_until_the_portal_says_otherwise()
    {
        await using var web = await WebFixture.CreateAsync();
        var (app, phone, session) = AppOn(web, new TestPhone(web) { Language = "de" });
        await using var _1 = app;
        var welcome = app.Render<Welcome>();
        Wait(welcome, "Adresse des Portals");
        Assert.Equal(MobileSession.DefaultPortal, session.PortalText);
        Assert.Null(session.Client);
        await session.ForgetAsync();
        await Assert.ThrowsAsync<ArgumentNullException>(() => session.RememberAsync(null!));
        // An address that is none is kept from before; the app simply is not linked.
        phone.Stored["cantibeam.portal"] = "http://";
        var (again, _, other) = AppOn(web, phone);
        await using var _2 = again;
        await other.StartAsync();
        await other.StartAsync();
        Assert.False(other.IsLinked);
    }

    public static TheoryData<string> Languages => ["nl", "de", "fr", "es"];

    /// <summary>Every text of the app has a translation in each language, with the same placeholders, and no file keeps texts no longer used.</summary>
    [Theory]
    [MemberData(nameof(Languages))]
    public void Every_text_of_the_app_is_translated(string language)
    {
        var used = UsedTexts();
        var path = Path.Combine(RepoRoot(), "src", "Cantibeam.Mobile.Ui", "Languages", language + ".json");
        var texts = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))!;
        var missing = used.Where(t => !texts.TryGetValue(t, out var translation) || string.IsNullOrWhiteSpace(translation)).Order(StringComparer.Ordinal).ToList();
        Assert.True(missing.Count == 0, $"{language}.json lacks {missing.Count}:{Environment.NewLine}{string.Join(Environment.NewLine, missing)}");
        var unused = texts.Keys.Where(k => !used.Contains(k)).ToList();
        Assert.True(unused.Count == 0, $"{language}.json has unused texts:{Environment.NewLine}{string.Join(Environment.NewLine, unused)}");
        foreach (var (english, translated) in texts)
        {
            Assert.True(Placeholders(english).SequenceEqual(Placeholders(translated)), $"Placeholders differ: {english} / {translated}");
        }

        // What the built app carries is this file.
        Assert.Equal(texts.Count, MobileText.Catalogue(language).Count);
    }

    /// <summary>
    /// The English texts the app can show: those its pages translate, the names of the usual tasks, and the reasons
    /// its portal client gives when something fails.
    /// </summary>
    private static HashSet<string> UsedTexts()
    {
        var root = RepoRoot();
        var texts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Sources(Path.Combine(root, "src", "Cantibeam.Mobile.Ui")))
        {
            var source = File.ReadAllText(file);
            foreach (var pattern in new[] { CallRegex(), DoneRegex(), FailureRegex() })
            {
                foreach (Match m in pattern.Matches(source))
                {
                    texts.Add(Regex.Unescape(m.Groups["text"].Value));
                }
            }

            // What the remote control says when the church computer does not do what was asked: whole sentences.
            if (Path.GetFileName(file) == "RemoteControl.cs")
            {
                // Line by line, without the lines that hold JSON in a raw string: its quotes would pair up wrongly.
                foreach (Match m in source.Split('\n').Where(l => !l.Contains("\"\"\"", StringComparison.Ordinal)).SelectMany(l => QuotedRegex().Matches(l)))
                {
                    var sentence = Regex.Unescape(m.Groups["text"].Value);
                    if (sentence.Contains(' ', StringComparison.Ordinal) && (sentence.EndsWith('.') || sentence.EndsWith('?')))
                    {
                        texts.Add(sentence);
                    }
                }
            }

            if (RoleNamesRegex().Match(source) is { Success: true } names)
            {
                foreach (Match m in QuotedRegex().Matches(names.Groups["names"].Value))
                {
                    texts.Add(m.Groups["text"].Value);
                }
            }
        }

        foreach (var file in Sources(Path.Combine(root, "src", "Cantibeam.Sync", "Client")))
        {
            foreach (Match m in FailureRegex().Matches(File.ReadAllText(file)))
            {
                texts.Add(Regex.Unescape(m.Groups["text"].Value));
            }
        }

        return texts;
    }

    private static IEnumerable<string> Sources(string folder) => Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories)
        .Where(f => (f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".razor", StringComparison.Ordinal))
                    && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                    && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    private static List<string> Placeholders(string text) => [.. PlaceholderRegex().Matches(text).Select(m => m.Value).Order(StringComparer.Ordinal)];

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Cantibeam.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    private const string Quoted = "\"(?<text>(?:[^\"\\\\]|\\\\.)+)\"";

    // T("…"), F("…"), Text.T("…") and Text.F("…").
    [GeneratedRegex(@"(?<![\w])(?:Text\.)?[TF]\(\s*" + Quoted)]
    private static partial Regex CallRegex();

    // RunAsync(…, "done"): the message after the action.
    [GeneratedRegex(@"RunAsync\((?:[^""]|""(?:[^""\\]|\\.)*"")*?,\s*" + Quoted + @"\)")]
    private static partial Regex DoneRegex();

    // new PortalClientException(PortalFailure.X, "…"): shown translated by the page that ran the call.
    [GeneratedRegex(@"new PortalClientException\(\s*PortalFailure\.\w+\s*,\s*(?:[^""]*?\?\s*)?" + Quoted)]
    private static partial Regex FailureRegex();

    [GeneratedRegex(@"RoleNames\s*=\s*\[(?<names>[^\]]+)\]")]
    private static partial Regex RoleNamesRegex();

    [GeneratedRegex(Quoted)]
    private static partial Regex QuotedRegex();

    [GeneratedRegex(@"\{\d+(?::[^}]+)?\}")]
    private static partial Regex PlaceholderRegex();

    [Fact]
    public async Task Songs_are_suggested_for_a_theme_on_the_schedule_page()
    {
        await using var web = await WebFixture.CreateAsync(settings: new Dictionary<string, string?> { ["Portal:AllowPrivateAiAddresses"] = "true" });
        await web.RegisterAsync();
        var owner = await OwnerAsync(web);
        await AddSongAsync(web, owner.Id);
        using var ai = new FakeAiServer("""{"songs":[{"id":1,"score":9,"reason":"Sings of grace."}]}""");
        await WithAsync<Cantibeam.Portal.Services.Organisations.OrganisationService, object?>(web, async o =>
        {
            await o.UpdateAiAsync(owner.Id, new Cantibeam.Portal.Services.Organisations.AiSettings("Custom", "test", ai.BaseUrl, null), Ct);
            return null;
        });

        // The app hears at the start that the organisation has an AI service.
        var (app, _, session) = AppOn(web);
        await using var _1 = app;
        await session.StartAsync();
        await session.LinkAsync(Portal, Ct);
        var id = (await session.Client!.CreateScheduleAsync(new NewScheduleRequest(new DateOnly(2027, 3, 7), "Morning service"), Ct)).Id;

        var page = app.Render<Schedule>(p => p.Add(s => s.Id, id));
        Wait(page, "This schedule is empty.");
        Set(page, "#add-kind", "song");
        Wait(page, "Suggest songs for a theme (AI)");

        // Without a theme the portal says what is missing.
        Click(page, "Suggest songs");
        Wait(page, "Enter the theme of the service.");
        Set(page, "#suggest-theme", "Grace");
        Set(page, "#suggest-extra", "for children");
        Click(page, "Suggest songs");
        Wait(page, "Sings of grace.");
        Assert.Contains("Hymns 12", page.Find("#songs-suggested").TextContent, StringComparison.Ordinal);
        Click(page, "Add");
        Wait(page, "Added to the schedule.");
        page.WaitForAssertion(() => Assert.Single(page.FindAll("li.item")), TimeSpan.FromSeconds(20));

        // Nothing that fits is said too.
        ai.Reply = """{"songs":[]}""";
        Click(page, "Suggest songs");
        Wait(page, "No songs in the library fit this theme.");
    }
}
