using System.Net;
using System.Text;
using Bunit;
using Cantibeam.Mobile.Ui.Pages;
using Cantibeam.Mobile.Ui.Services;
using Cantibeam.Portal.Services.Planning;
using Cantibeam.Sync.Client;
using Cantibeam.Sync.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Cantibeam.Portal.Tests;

/// <summary>The app's part of working as a team: answers, days away, own notes, proposals, reading along and the remote control.</summary>
public sealed partial class MobileAppTests
{
    /// <summary>A connection that can be cut, as a phone in a church cellar has it.</summary>
    private sealed class Line(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public bool Cut { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Cut ? throw new HttpRequestException("No connection.") : base.SendAsync(request, cancellationToken);
    }

    /// <summary>Cantibeam on the church computer, as far as the remote control goes.</summary>
    private sealed class ChurchComputer : HttpMessageHandler
    {
        public string Token { get; set; } = "the-token";

        public HttpStatusCode? Refuse { get; set; }

        public bool Off { get; set; }

        public int Slide { get; private set; }

        public bool Black { get; private set; }

        public List<string> Commands { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Off)
            {
                throw new HttpRequestException("Nobody there.");
            }

            if (Refuse is { } status)
            {
                return new HttpResponseMessage(status);
            }

            if (request.Headers.Authorization?.Parameter != Token)
            {
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            }

            if (request.Method == HttpMethod.Post)
            {
                var body = await request.Content!.ReadAsStringAsync(cancellationToken);
                Commands.Add(body);
                Slide += body.Contains("\"next\"", StringComparison.Ordinal) ? 1 : body.Contains("\"previous\"", StringComparison.Ordinal) ? -1 : 0;
                Black ^= body.Contains("\"black\"", StringComparison.Ordinal);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"ok\":true}", Encoding.UTF8, "application/json") };
            }

            var json = "{\"state\":{\"title\":\"Amazing Grace\",\"index\":" + Slide + ",\"isBlack\":" + (Black ? "true" : "false")
                       + ",\"liveItem\":1,\"slides\":[{\"label\":\"Verse 1\",\"lines\":[\"Amazing grace\",\"how sweet the sound\"]},{\"label\":\"Verse 2\",\"lines\":[\"Twas grace\"]}],"
                       + "\"schedule\":[{\"title\":\"Welcome\",\"kind\":\"announcement\"},{\"title\":\"Amazing Grace\",\"kind\":\"song\"}]}}";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    [Fact]
    public async Task A_task_is_answered_on_the_overview_and_on_the_schedule()
    {
        await using var web = await WebFixture.CreateAsync();
        var (app, _, session) = await LinkedAsync(web);
        await using var _1 = app;
        var owner = await OwnerAsync(web);
        var mark = await AddMemberAsync(web, owner);
        var day = DateOnly.FromDateTime(DateTime.Today).AddDays(4);
        var id = (await session.Client!.CreateScheduleAsync(new NewScheduleRequest(day, "Morning service"), Ct)).Id;
        await session.Client.AddRoleAsync(id, new NewRoleRequest("Sound", owner.Id), Ct);
        var others = (await session.Client.AddRoleAsync(id, new NewRoleRequest("Music", mark.Id), Ct)).Roles.Single(r => r.Role == "Music").Id;
        await WithAsync<AvailabilityService, Guid>(web, a => a.AddAsync(mark.Id, day, day, "Holiday", Ct));

        var home = app.Render<Home>();
        Click(home, "I will do it");
        Wait(home, "You do it");
        Assert.Equal(MemberApi.Accepted, Assert.Single((await session.Client.OverviewAsync(Ct)).Tasks).Answer);
        Click(home, "I cannot after all");
        Wait(home, "You cannot");

        // The schedule shows the same answer, what the others said and who is away; someone else's task is not answered here.
        var page = app.Render<Schedule>(p => p.Add(s => s.Id, id));
        Wait(page, "You cannot");
        Assert.Contains("No answer yet", page.Markup, StringComparison.Ordinal);
        Assert.Contains("Away that day", page.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Holiday", page.Markup, StringComparison.Ordinal);
        Click(page, "I can after all");
        Wait(page, "You do it");
        var failure = await Assert.ThrowsAsync<PortalClientException>(() => session.Client.AnswerRoleAsync(others, true, Ct));
        Assert.Equal(PortalFailure.Refused, failure.Failure);
    }

    [Fact]
    public async Task Days_away_are_kept_on_their_page()
    {
        await using var web = await WebFixture.CreateAsync();
        var (app, _, session) = await LinkedAsync(web);
        await using var _1 = app;
        var first = DateOnly.FromDateTime(DateTime.Today).AddDays(10);

        var page = app.Render<Away>();
        Wait(page, "You noted no days away.");
        Click(page, "Add");
        Wait(page, "Choose the first day.");
        Set(page, "#away-from", first.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        Set(page, "#away-to", first.AddDays(-1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        Click(page, "Add");
        page.WaitForAssertion(() => Assert.NotNull(page.Find(".alert-error")), TimeSpan.FromSeconds(20));
        Set(page, "#away-to", first.AddDays(6).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        Set(page, "#away-reason", "Holiday");
        Click(page, "Add");
        Wait(page, "Noted.");
        Wait(page, "Holiday");
        var kept = Assert.Single(await session.Client!.AwayAsync(Ct));
        Assert.Equal((first, first.AddDays(6), "Holiday"), (kept.From, kept.To, kept.Reason));

        page.Find("#away-list button").Click();
        Wait(page, "You noted no days away.");
        Assert.Empty(await session.Client.AwayAsync(Ct));
    }

    [Fact]
    public async Task A_song_gets_an_own_note_and_is_proposed_for_a_service()
    {
        await using var web = await WebFixture.CreateAsync();
        var (app, _, session) = await LinkedAsync(web);
        await using var _1 = app;
        var owner = await OwnerAsync(web);
        var mark = await AddMemberAsync(web, owner);
        using var marks = await FakePhone.LinkedAsync(web, mark.Id);
        var song = await AddSongAsync(web, owner.Id);
        var id = (await session.Client!.CreateScheduleAsync(new NewScheduleRequest(DateOnly.FromDateTime(DateTime.Today).AddDays(4), "Morning service"), Ct)).Id;

        // An own note: only its writer reads it, on the song and in a schedule the song is in.
        var view = app.Render<SongView>(p => p.Add(s => s.Id, song));
        Click(view, "Write a note for myself");
        Set(view, "#my-note", "Capo 2, intro twice");
        Click(view, "Save");
        view.WaitForAssertion(() => Assert.Equal("Capo 2, intro twice", view.Find("#my-note-text").TextContent), TimeSpan.FromSeconds(20));
        Assert.Null((await marks.Client.SongAsync(song, Ct)).MyNote);

        // Proposed from the song's page, for a coming service.
        Click(view, "Show the coming services");
        Set(view, "#propose-note", "After the sermon");
        Click(view, "Propose");
        Wait(view, "The song was proposed.");
        Click(view, "Propose");
        Wait(view, "This song is proposed for this service already.");

        // The schedule lists the proposal; adding it puts the song in the schedule and the proposal is done with.
        var page = app.Render<Schedule>(p => p.Add(s => s.Id, id));
        Wait(page, "Proposed by Olivia Owner");
        Assert.Contains("After the sermon", page.Markup, StringComparison.Ordinal);
        page.Find("#proposals .btn-primary").Click();
        Wait(page, "Added to the schedule.");
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("#proposals")), TimeSpan.FromSeconds(20));
        var detail = await session.Client.ScheduleAsync(id, Ct);
        Assert.Equal("Capo 2, intro twice", Assert.Single(detail.Items).MyNote);
        Assert.Null(Assert.Single((await marks.Client.ScheduleAsync(id, Ct)).Items).MyNote);

        // A proposal of another member is set aside.
        var other = await WithAsync<Cantibeam.Portal.Services.Library.SongLibraryService, Guid>(web, s => s.SaveAsync(owner.Id, new Cantibeam.Core.Songs.Song { Title = "Be Thou My Vision", Lyrics = "Line" }, Ct));
        await marks.Client.ProposeAsync(id, other, null, Ct);
        var again = app.Render<Schedule>(p => p.Add(s => s.Id, id));
        Wait(again, "Proposed by Mark Member");
        again.Find("#proposals .btn:not(.btn-primary)").Click();
        again.WaitForAssertion(() => Assert.Empty(again.FindAll("#proposals")), TimeSpan.FromSeconds(20));
        Assert.Single((await session.Client.ScheduleAsync(id, Ct)).Items);
    }

    [Fact]
    public async Task Reading_along_goes_from_item_to_item_and_works_without_a_connection()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        Line? line = null;
        var (app, phone, session) = AppOn(web, through: server => line = new Line(server));
        await using var _1 = app;
        await session.StartAsync();
        await session.LinkAsync(Portal, Ct);
        var owner = await OwnerAsync(web);
        var song = await AddSongAsync(web, owner.Id);
        var id = (await session.Client!.CreateScheduleAsync(new NewScheduleRequest(DateOnly.FromDateTime(DateTime.Today).AddDays(4), "Morning service"), Ct)).Id;
        await session.Client.AddItemAsync(id, new NewItemRequest("announcement", Title: "Welcome", Text: "Good morning"), Ct);
        await session.Client.AddItemAsync(id, new NewItemRequest("song", SongId: song), Ct);

        // Opening the schedule keeps it on the phone.
        var page = app.Render<Schedule>(p => p.Add(s => s.Id, id));
        Wait(page, "Read along");
        Assert.Empty(page.FindAll("#kept-notice"));
        page.WaitForAssertion(() => Assert.Single(phone.Files), TimeSpan.FromSeconds(20));

        line!.Cut = true;
        var offline = app.Render<Schedule>(p => p.Add(s => s.Id, id));
        offline.WaitForAssertion(() => Assert.NotNull(offline.Find("#kept-notice")), TimeSpan.FromSeconds(20));
        Assert.Contains("Amazing Grace", offline.Markup, StringComparison.Ordinal);

        // The lists show what the phone kept, so the schedule can be found without a connection.
        var list = app.Render<Schedules>();
        list.WaitForAssertion(() => Assert.NotNull(list.Find("#kept-notice")), TimeSpan.FromSeconds(20));
        Assert.Contains($"schedules/{id}", list.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain(list.FindAll("button"), b => b.TextContent.Trim() == "New");
        var home = app.Render<Home>();
        home.WaitForAssertion(() => Assert.NotNull(home.Find("#kept")), TimeSpan.FromSeconds(20));
        Assert.Contains($"schedules/{id}", home.Markup, StringComparison.Ordinal);

        // Reading along: one item at a time, the screen stays on, and the song comes with its chords.
        var play = app.Render<Play>(p => p.Add(s => s.Id, id));
        Wait(play, "1 of 2");
        Assert.True(phone.ScreenKeptOn);
        Assert.Contains("Good morning", play.Markup, StringComparison.Ordinal);
        Assert.True(play.Find("#play-previous").HasAttribute("disabled"));
        play.Find("#play-next").Click();
        Wait(play, "2 of 2");
        Assert.Contains("how sweet the sound", play.Markup, StringComparison.Ordinal);
        Assert.NotEmpty(play.FindAll(".sheet-bar"));
        Assert.True(play.Find("#play-next").HasAttribute("disabled"));

        // A swipe to the right goes back; reading down is no swipe.
        var surface = play.Find(".play");
        surface.TouchStart(new Microsoft.AspNetCore.Components.Web.TouchEventArgs { ChangedTouches = [new() { ClientX = 100, ClientY = 300 }] });
        play.Find(".play").TouchEnd(new Microsoft.AspNetCore.Components.Web.TouchEventArgs { ChangedTouches = [new() { ClientX = 110, ClientY = 80 }] });
        Assert.Contains("2 of 2", play.Markup, StringComparison.Ordinal);
        play.Find(".play").TouchStart(new Microsoft.AspNetCore.Components.Web.TouchEventArgs { ChangedTouches = [new() { ClientX = 100, ClientY = 300 }] });
        play.Find(".play").TouchEnd(new Microsoft.AspNetCore.Components.Web.TouchEventArgs { ChangedTouches = [new() { ClientX = 260, ClientY = 310 }] });
        Wait(play, "1 of 2");

        play.Find("#play-scroll").Click();
        Wait(play, "Stop scrolling");
        Wait(play, "Speed 3");
        Click(play, "+");
        Wait(play, "Speed 4");

        // Leaving lets the screen sleep again. A schedule the phone never read cannot be shown without a connection.
        await play.InvokeAsync(play.Instance.Dispose);
        Assert.False(phone.ScreenKeptOn);
        var unknown = app.Render<Play>(p => p.Add(s => s.Id, Guid.NewGuid()));
        unknown.WaitForAssertion(() => Assert.NotNull(unknown.Find(".alert-error")), TimeSpan.FromSeconds(20));

        // Signing the phone out removes what it kept.
        line.Cut = false;
        await session.ForgetAsync();
        Assert.Empty(phone.Files);
    }

    [Fact]
    public async Task The_phone_keeps_only_the_last_schedules()
    {
        await using var web = await WebFixture.CreateAsync();
        var (app, phone, session) = await LinkedAsync(web);
        await using var _1 = app;
        for (var i = 0; i < MobileSession.KeptSchedules + 2; i++)
        {
            var id = (await session.Client!.CreateScheduleAsync(new NewScheduleRequest(DateOnly.FromDateTime(DateTime.Today).AddDays(i + 1), "Service " + i), Ct)).Id;
            Assert.False((await session.ScheduleAsync(id, Ct)).Kept);
        }

        Assert.Equal(MobileSession.KeptSchedules, phone.Files.Count);
        Assert.Equal(MobileSession.KeptSchedules, (await session.KeptAsync()).Count);

        // The portal refused the link (it was removed there): the portal client then forgets the token, and what
        // the phone kept of the member goes with it, also when no page is open to notice.
        await session.SaveAsync(null, Ct);
        Assert.Empty(phone.Files);
        Assert.Empty(await session.KeptAsync());
    }

    [Fact]
    public async Task The_remote_control_drives_the_church_computer()
    {
        await using var web = await WebFixture.CreateAsync();
        var (app, phone, _) = AppOn(web);
        await using var _1 = app;
        var computer = new ChurchComputer();
        var remote = app.Services.GetRequiredService<RemoteControl>();
        remote.MakeHandler = _ => computer;
        Remote.Interval = TimeSpan.FromMilliseconds(50);

        // The page works without a link to the portal. What is typed is checked before anything is kept.
        var page = app.Render<Remote>();
        Click(page, "Connect");
        Wait(page, "Enter the address Cantibeam shows under Options");
        Set(page, "#remote-address", "192.168.1.20");
        Click(page, "Connect");
        Wait(page, "Paste the control token");
        Set(page, "#remote-token", "wrong");
        Click(page, "Connect");
        Wait(page, "The control token is not right.");
        Assert.False(remote.IsSetUp);
        Assert.DoesNotContain(RemoteControl.TokenKey, phone.Stored.Keys);

        Set(page, "#remote-token", "the-token");
        Click(page, "Connect");
        page.WaitForAssertion(() => Assert.Equal("Amazing Grace", page.Find("#remote-title").TextContent), TimeSpan.FromSeconds(20));
        Assert.Equal("https://192.168.1.20:1113/", phone.Stored[RemoteControl.AddressKey]);
        Assert.Contains("Verse 1", page.Markup, StringComparison.Ordinal);
        Assert.Equal(2, page.FindAll("#remote-items li").Count);

        page.Find("#remote-next").Click();
        Wait(page, "Verse 2");
        page.Find("#remote-black").Click();
        page.WaitForAssertion(() => Assert.Equal("true", page.Find("#remote-black").GetAttribute("aria-pressed")), TimeSpan.FromSeconds(20));
        page.WaitForAssertion(() => page.FindAll("#remote-items button")[0].Click());
        page.WaitForAssertion(() => Assert.Equal(["{\"action\":\"next\"}", "{\"action\":\"black\"}", "{\"action\":\"item\",\"index\":0}"], computer.Commands), TimeSpan.FromSeconds(20));

        // The page follows what is done on the computer itself, and says when the computer is gone.
        computer.Off = true;
        Wait(page, "The church computer does not answer.");
        computer.Off = false;
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(".alert-error")), TimeSpan.FromSeconds(20));

        page.Find("#remote-forget").Click();
        page.WaitForAssertion(() => Assert.NotNull(page.Find("#remote-address")), TimeSpan.FromSeconds(20));
        Assert.DoesNotContain(RemoteControl.AddressKey, phone.Stored.Keys);
        Remote.Interval = TimeSpan.FromSeconds(2);
    }

    [Fact]
    public async Task The_remote_control_explains_what_the_computer_answers()
    {
        await using var web = await WebFixture.CreateAsync();
        var phone = new TestPhone(web);
        var computer = new ChurchComputer();
        using var remote = new RemoteControl(phone) { MakeHandler = _ => computer };

        Assert.Equal("https://192.168.1.20:1113/", RemoteControl.Normalise(" 192.168.1.20 ")!.AbsoluteUri);
        Assert.Equal("https://church-pc:1200/", RemoteControl.Normalise("church-pc:1200")!.AbsoluteUri);
        Assert.Equal(443, RemoteControl.Normalise("https://192.168.1.20:443/remote")!.Port);
        Assert.Equal("http://10.0.0.5:1113/", RemoteControl.Normalise("http://10.0.0.5")!.AbsoluteUri);
        Assert.Null(RemoteControl.Normalise("ftp://10.0.0.5"));
        Assert.Null(RemoteControl.Normalise("https://user:secret@10.0.0.5"));
        Assert.Null(RemoteControl.Normalise("  "));

        Assert.Equal("Set the church computer first.", (await Assert.ThrowsAsync<RemoteException>(() => remote.StateAsync(Ct))).Message);
        var state = await remote.SetUpAsync("192.168.1.20", " the-token ", Ct);
        Assert.Equal(("Amazing Grace", 0, false, 1, 2, 2), (state.Title, state.Index, state.IsBlack, state.LiveItem, state.Slides.Count, state.Schedule.Count));

        computer.Refuse = HttpStatusCode.TooManyRequests;
        Assert.StartsWith("Too many tries", (await Assert.ThrowsAsync<RemoteException>(() => remote.CommandAsync("next", cancellationToken: Ct))).Message, StringComparison.Ordinal);
        computer.Refuse = HttpStatusCode.NotFound;
        Assert.StartsWith("Control with a token is turned off", (await Assert.ThrowsAsync<RemoteException>(() => remote.StateAsync(Ct))).Message, StringComparison.Ordinal);
        computer.Refuse = HttpStatusCode.BadRequest;
        Assert.Equal("The church computer refused the command.", (await Assert.ThrowsAsync<RemoteException>(() => remote.CommandAsync("fly", cancellationToken: Ct))).Message);
        computer.Refuse = null;

        // Another computer that does not work out leaves the one that was set.
        computer.Token = "changed";
        await Assert.ThrowsAsync<RemoteException>(() => remote.SetUpAsync("192.168.1.99", "nope", Ct));
        Assert.Equal("192.168.1.20", remote.Address!.Host);
        computer.Token = "the-token";
        await remote.CommandAsync("next", cancellationToken: Ct);
        Assert.Equal(1, (await remote.StateAsync(Ct)).Index);

        // A phone that starts again knows the computer still.
        using var later = new RemoteControl(phone) { MakeHandler = _ => computer };
        await later.StartAsync();
        Assert.True(later.IsSetUp);
        Assert.Equal(1, (await later.StateAsync(Ct)).Index);
    }

    [Fact]
    public async Task Notifications_tell_about_tasks_reminders_and_changed_schedules()
    {
        // The portal says what day it is, so its clock is the one that is set ahead.
        var clock = new ShiftedClock();
        await using var web = await WebFixture.CreateAsync(clock: clock);
        var (app, phone, session) = await LinkedAsync(web);
        await using var _1 = app;
        var owner = await OwnerAsync(web);
        var mark = await AddMemberAsync(web, owner);
        using var marks = await FakePhone.LinkedAsync(web, mark.Id);
        var day = (await session.Client!.OverviewAsync(Ct)).Today.AddDays(6);
        var early = (await session.Client!.CreateScheduleAsync(new NewScheduleRequest(day, "Morning service"), Ct)).Id;
        await marks.Client.AddRoleAsync(early, new NewRoleRequest("Sound", owner.Id), Ct);
        var news = app.Services.GetRequiredService<MobileNews>();
        phone.Allow = true;
        Assert.True(await news.TurnOnAsync(Ct));

        // The task that was there already is not announced.
        Assert.Empty(await news.CheckAsync(Ct));

        // A new task: once, with the way to the service.
        var late = (await marks.Client.CreateScheduleAsync(new NewScheduleRequest(day.AddDays(1), "Evening service"), Ct)).Id;
        await marks.Client.AddRoleAsync(late, new NewRoleRequest("Reader", owner.Id), Ct);
        var task = Assert.Single(await news.CheckAsync(Ct));
        Assert.Equal("New task: Reader", task.Title);
        Assert.StartsWith("Evening service, ", task.Text, StringComparison.Ordinal);
        Assert.EndsWith("Open it to say whether you can.", task.Text, StringComparison.Ordinal);
        Assert.Equal("schedules/" + late.ToString("D"), task.Route);
        Assert.Empty(await news.CheckAsync(Ct));

        // Someone else changes a service I have a task in: one notice. My own change gives none.
        await marks.Client.AddItemAsync(early, new NewItemRequest("announcement", Title: "Welcome", Text: "Hello"), Ct);
        var changed = Assert.Single(await news.CheckAsync(Ct));
        Assert.Equal("Morning service", changed.Title);
        Assert.StartsWith("The schedule of ", changed.Text, StringComparison.Ordinal);
        Assert.Empty(await news.CheckAsync(Ct));
        await session.Client.AddItemAsync(early, new NewItemRequest("announcement", Title: "Notices", Text: "Hello"), Ct);
        Assert.Empty(await news.CheckAsync(Ct));

        // A change while that schedule is on screen gives none either, also not later.
        news.Viewing = "schedules/" + early.ToString("D");
        await marks.Client.AddItemAsync(early, new NewItemRequest("announcement", Title: "Blessing", Text: "Go"), Ct);
        Assert.Empty(await news.CheckAsync(Ct));
        news.Viewing = "songs";
        Assert.Empty(await news.CheckAsync(Ct));

        // Two days before: a reminder for each task, once.
        clock.Advance(TimeSpan.FromDays(4));
        var reminder = Assert.Single(await news.CheckAsync(Ct));
        Assert.EndsWith(": Sound", reminder.Title, StringComparison.Ordinal);
        Assert.Equal("Morning service", reminder.Text);
        Assert.Empty(await news.CheckAsync(Ct));
        clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal("Evening service", Assert.Single(await news.CheckAsync(Ct)).Text);
        Assert.Empty(await news.CheckAsync(Ct));
    }
}
