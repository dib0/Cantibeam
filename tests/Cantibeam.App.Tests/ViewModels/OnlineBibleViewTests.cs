using System.Net;
using System.Net.Http;
using Cantibeam.App.ViewModels;
using Cantibeam.Core.Bible;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Settings;

namespace Cantibeam.App.Tests.ViewModels;

public class OnlineBibleViewTests
{
    private sealed class Service : HttpMessageHandler
    {
        public bool IsDown { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var json = request.RequestUri!.AbsolutePath.EndsWith("/books", StringComparison.Ordinal)
                ? """{"data":[{"id":"JHN","name":"Johannes","chapters":[{"number":"3"}]}]}"""
                : """{"data":{"copyright":"(c) Bond","content":[{"type":"tag","items":[{"text":"Alzo lief","type":"text","attrs":{"verseId":"JHN.3.16"}}]}]}}""";
            return Task.FromResult(new HttpResponseMessage(IsDown ? HttpStatusCode.BadGateway : HttpStatusCode.OK) { Content = new StringContent(json) });
        }
    }

    private static Bible Local(string name) => new(name, name, [new BibleBook(43, "John", "Jn", [new BibleChapter(3, [new BibleVerse(16, name + " text")])])]);

    [Fact]
    public Task Online_text_is_fetched_and_shown_beside_files() => UI.Run(async () =>
    {
        var service = new Service();
        using var client = new ApiBibleClient("k", service);
        var online = OnlineBibleText.Create(new OnlineBibleInfo("b1", "NL"), client);
        using var vm = new BibleViewModel();
        vm.SetBibles([Local("KJV"), Local("WEB"), online], "KJV", "WEB", ["NL"]);
        Assert.True(vm.HasThirdBible);
        vm.ReferenceText = "John 3:16";
        Assert.Null(vm.Passage);
        Assert.Equal("Fetching the text from API.Bible...", vm.PreviewText);
        await UI.WaitFor(() => vm.Passage is not null, 10000, "the online text");
        Assert.Equal(["KJV", "WEB", "NL"], vm.Passage!.AllBibles);
        Assert.Contains("Alzo lief", vm.PreviewText, StringComparison.Ordinal);
        Assert.Contains("(c) Bond", vm.PreviewText, StringComparison.Ordinal);

        // As the first Bible its books are listed too; words cannot be searched in it.
        vm.SelectedBible = online;
        Assert.Equal("Johannes", Assert.Single(vm.Books).Name);
        vm.ReferenceText = "grace and peace";
        Assert.StartsWith("Words can only be searched", vm.PreviewText, StringComparison.Ordinal);

        // Without a second Bible the third is not used either.
        vm.SelectedBible = vm.Bibles[0];
        vm.SecondBible = vm.SecondBibles[0];
        vm.ReferenceText = "John 3:16";
        Assert.Equal(["KJV"], vm.Passage!.AllBibles);

        service.IsDown = true;
        using var other = new ApiBibleClient("k", new Service { IsDown = true });
        vm.SetBibles([OnlineBibleText.Create(new OnlineBibleInfo("b2", "Down"), other)], "Down");
        await UI.WaitFor(() => vm.PreviewText.Contains("502", StringComparison.Ordinal), 10000, "the error");
    });

    [Fact]
    public Task Old_online_text_in_a_schedule_is_fetched_again_or_flagged() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var service = new Service();
        h.Data.Services.ApiBibleHandler = () => service;
        h.Settings.ApiBibleKeyValue = "k";
        h.Settings.OnlineBibles = [new OnlineBibleInfo("b1", "NL")];
        h.Data.Services.ApplyOnlineBibles();
        var old = new BiblePassageItem("Johannes 3:16", "NL", [new PassageVerse(3, 16, "oud")]) { FetchedOn = new DateOnly(2020, 1, 1) };
        var unknown = new BiblePassageItem("Johannes 3:16", "Gone", [new PassageVerse(3, 16, "oud")]) { FetchedOn = new DateOnly(2020, 1, 1) };
        h.Vm.InsertItem(old, 0);
        h.Vm.InsertItem(unknown, 1);
        await h.Vm.RunServiceCheckAsync();
        await h.Vm.PassagesRefreshed;
        Assert.Equal("Alzo lief", Assert.Single(old.Verses).Text);
        Assert.False(old.IsExpired(DateOnly.FromDateTime(DateTime.Now)));
        Assert.Contains("more than 30 days old", unknown.Problem, StringComparison.Ordinal);
        Assert.Equal("oud", Assert.Single(unknown.Verses).Text);
    });

    [Fact]
    public async Task Online_bibles_are_chosen_in_options()
    {
        var settings = new AppSettings { ApiBibleKeyValue = "old", OnlineBibles = [new OnlineBibleInfo("b1", "Een", "Dutch")] };
        string? asked = null;
        var fail = false;
        var vm = new OptionsViewModel(settings, [], [], [])
        {
            ListOnlineBibles = key =>
            {
                asked = key;
                return fail ? throw new OnlineBibleException("No.") : Task.FromResult<IReadOnlyList<OnlineBibleInfo>>([new("b1", "Een", "Dutch"), new("b2", "Two", "English")]);
            },
        };
        Assert.Equal("A key is stored", vm.ApiBibleKeyState);
        await vm.FindOnlineBiblesCommand.ExecuteAsync(null);
        Assert.Equal("old", asked);
        Assert.Equal("2 Bibles found.", vm.OnlineBibleStatus);
        vm.OnlineBibleFilter = "engl";
        Assert.Single(vm.OnlineBiblesShown).IsChosen = true;
        fail = true;
        vm.NewApiBibleKey = " new ";
        await vm.FindOnlineBiblesCommand.ExecuteAsync(null);
        Assert.Equal(("new", "No."), (asked, vm.OnlineBibleStatus));
        vm.Apply();
        Assert.Equal("new", settings.ApiBibleKeyValue);
        Assert.Equal(["b1", "b2"], settings.OnlineBibles.Select(b => b.Id));

        vm.RemoveApiBibleKeyCommand.Execute(null);
        Assert.False(vm.FindOnlineBiblesCommand.CanExecute(null));
        Assert.Equal("No key yet", vm.ApiBibleKeyState);
        vm.Apply();
        Assert.Null(settings.ApiBibleKeyValue);
    }
}
