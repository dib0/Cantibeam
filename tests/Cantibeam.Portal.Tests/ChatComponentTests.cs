using Bunit;
using Cantibeam.Portal.Components.Pages;
using Cantibeam.Portal.Services.Chat;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Cantibeam.Portal.Tests;

/// <summary>The portal pages around the chat: the page that starts the chat's script, and the photo and logo uploads.</summary>
public sealed class ChatComponentTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];

    private static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_chat_page_hands_its_script_the_texts_and_stops_it_when_left()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var context = ComponentTests.Context(portal, owner);
        var script = context.JSInterop.SetupModule("./js/chat/chat.js");
        script.Mode = JSRuntimeMode.Loose;
        var service = Guid.NewGuid();
        context.Services.GetRequiredService<NavigationManager>().NavigateTo($"/chat?service={service}");

        var page = context.Render<Chat>();
        page.WaitForAssertion(() => Assert.Single(script.Invocations, i => i.Identifier == "start"));
        Assert.NotNull(page.Find("#chat-root"));
        var start = script.Invocations.Single(i => i.Identifier == "start");
        var config = start.Arguments[1]!;
        T Value<T>(string name) => (T)config.GetType().GetProperty(name)!.GetValue(config)!;
        Assert.Equal("/chat/api", Value<string>("api"));
        Assert.Equal(owner.Id, Value<Guid>("me"));
        Assert.Equal(service, Value<Guid?>("service"));
        Assert.False(string.IsNullOrEmpty(Value<string>("token")));

        // Every text the script asks for is in what the page hands over, and none is empty.
        var texts = Value<Dictionary<string, string>>("texts");
        Assert.All(texts.Values, t => Assert.False(string.IsNullOrWhiteSpace(t)));
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Cantibeam.Portal", "wwwroot", "js", "chat", "chat.js"));
        var asked = System.Text.RegularExpressions.Regex.Matches(source, @"\bt\.([A-Za-z]+)\b").Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        Assert.Empty(asked.Except(texts.Keys));
        Assert.Empty(texts.Keys.Except(asked));

        await context.DisposeAsync();
        Assert.Contains(script.Invocations, i => i.Identifier == "stop");
    }

    [Fact]
    public async Task The_profile_page_sends_a_photo_and_the_organisation_page_a_logo()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        await using var context = ComponentTests.Context(portal, owner);
        var sending = context.JSInterop.Setup<string?>("cantibeam.photo", _ => true);

        // The script answers nothing when the portal took the photo: the page then shows it.
        IRenderedComponent<IComponent> profile = context.Render<Profile>();
        profile.WaitForAssertion(() => Assert.NotNull(profile.Find("#photo")));
        Assert.Empty(profile.FindAll("img.chat-avatar"));
        using (var picture = new MemoryStream(Png))
        {
            await portal.Get<ChatService>().SetPhotoAsync(owner.Id, picture, Ct);
        }

        sending.SetResult(null);
        profile.Find("#photo").Change(new ChangeEventArgs());
        profile.WaitForAssertion(() => Assert.Contains($"/chat/api/photo/{owner.Id}?v=1", profile.Find("img.chat-avatar").GetAttribute("src"), StringComparison.Ordinal));
        Assert.Contains("Your photo was saved.", profile.Markup, StringComparison.Ordinal);
        Assert.Equal("/chat/api/photo", sending.Invocations.Single().Arguments[1]);
        profile.FindAll("button").Single(b => b.TextContent.Trim() == "Remove photo").Click();
        profile.WaitForAssertion(() => Assert.Empty(profile.FindAll("img.chat-avatar")));

        // The logo of the organisation, the same way; a refusal shows the portal's reason.
        IRenderedComponent<IComponent> page = context.Render<Organisation>();
        page.WaitForAssertion(() => Assert.NotNull(page.Find("#org-logo")));
        using (var picture = new MemoryStream(Png))
        {
            await portal.Organisations.SetLogoAsync(owner.Id, picture, Ct);
        }

        page.Find("#org-logo").Change(new ChangeEventArgs());
        page.WaitForAssertion(() => Assert.Contains("/chat/api/logo?v=1", page.Find("img.org-logo-large").GetAttribute("src"), StringComparison.Ordinal));
        Assert.Contains("The logo was saved.", page.Markup, StringComparison.Ordinal);
        Assert.Equal([512, false], sending.Invocations.Last().Arguments.Skip(3));
        page.FindAll("button").Single(b => b.TextContent.Trim() == "Remove logo").Click();
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("img.org-logo-large")));
    }

    [Fact]
    public async Task A_refused_photo_or_logo_shows_the_reason()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        await using var context = ComponentTests.Context(portal, owner);
        context.JSInterop.Setup<string?>("cantibeam.photo", _ => true).SetResult("The photo is too large. Choose a smaller picture.");

        IRenderedComponent<IComponent> profile = context.Render<Profile>();
        profile.WaitForAssertion(() => Assert.NotNull(profile.Find("#photo")));
        profile.Find("#photo").Change(new ChangeEventArgs());
        profile.WaitForAssertion(() => Assert.Contains("The photo is too large.", profile.Find(".alert-error").TextContent, StringComparison.Ordinal));

        IRenderedComponent<IComponent> page = context.Render<Organisation>();
        page.WaitForAssertion(() => Assert.NotNull(page.Find("#org-logo")));
        page.Find("#org-logo").Change(new ChangeEventArgs());
        page.WaitForAssertion(() => Assert.Contains("The photo is too large.", page.Find(".alert-error").TextContent, StringComparison.Ordinal));
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Cantibeam.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
