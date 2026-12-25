using Bunit;
using Cantibeam.Mobile.Ui.Layout;
using Cantibeam.Mobile.Ui.Pages;
using Cantibeam.Mobile.Ui.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Cantibeam.Portal.Tests;

/// <summary>The lock on the app: a PIN code, fingerprint or face, and the time the app stays open.</summary>
public sealed partial class MobileAppTests
{
    private static IRenderedComponent<MainLayout> Layout(BunitContext app) =>
        app.Render<MainLayout>(p => p.Add(l => l.Body, (RenderFragment)(b => b.AddContent(0, "The page itself"))));

    private static void Locked(IRenderedComponent<MainLayout> layout, bool locked) => layout.WaitForAssertion(() =>
    {
        Assert.Equal(locked, layout.Markup.Contains("Cantibeam is locked", StringComparison.Ordinal));
        Assert.Equal(!locked, layout.Markup.Contains("The page itself", StringComparison.Ordinal));
        // The menu is not there to walk past the lock with.
        Assert.Equal(!locked, layout.Markup.Contains("class=\"tabs\"", StringComparison.Ordinal));
    });

    // The More page once it read everything: before that it is drawn again, and a field found earlier is gone.
    private static IRenderedComponent<More> LoadedMore(BunitContext app)
    {
        var more = app.Render<More>();
        more.WaitForAssertion(() => Assert.NotNull(more.Find("#my-name")), TimeSpan.FromSeconds(20));
        return more;
    }

    private static async Task EnterAsync(IRenderedComponent<MainLayout> layout, string pin)
    {
        Set(layout, "#lock-pin", pin);
        layout.WaitForAssertion(() => layout.Find("form.lock").Submit());
        await Task.CompletedTask;
    }

    [Fact]
    public async Task The_app_is_locked_with_a_pin_code_and_opens_with_it_or_with_a_fingerprint()
    {
        await using var web = await WebFixture.CreateAsync();
        var (app, phone, session) = await LinkedAsync(web);
        var appLock = app.Services.GetRequiredService<AppLock>();
        var layout = Layout(app);
        Locked(layout, false);

        // Setting the PIN code: 4 to 8 digits, twice the same.
        var more = LoadedMore(app);
        Wait(more, "Ask for a PIN code when the app is opened");
        async Task SetAsync(string pin, string again)
        {
            Set(more, "#pin-new", pin);
            Set(more, "#pin-again", again);
            more.WaitForAssertion(() => more.Find("#pin-new").Closest("form")!.Submit());
            await Task.CompletedTask;
        }

        await SetAsync("123", "123");
        Wait(more, "Choose a PIN code of 4 to 8 digits.");
        await SetAsync("12a45", "12a45");
        Wait(more, "Choose a PIN code of 4 to 8 digits.");
        await SetAsync("2580", "2581");
        Wait(more, "The PIN codes are not the same.");
        Assert.False(appLock.IsSet);
        await SetAsync("2580", "2580");
        Wait(more, "The PIN code was set.");
        Assert.True(appLock.IsSet);
        Assert.False(appLock.IsLocked);
        // The code itself is not what the phone keeps.
        Assert.DoesNotContain("2580", phone.Stored[AppLock.PinKey], StringComparison.Ordinal);
        Assert.Equal(1, appLock.Minutes);

        // Away for less than the minute the app stays open: nothing; for longer: locked.
        phone.LeaveFor(TimeSpan.FromSeconds(40));
        Locked(layout, false);
        phone.LeaveFor(TimeSpan.FromSeconds(61));
        Locked(layout, true);

        // A wrong code, then the right one.
        await EnterAsync(layout, "0000");
        layout.WaitForAssertion(() => Assert.Contains("Wrong PIN code.", layout.Markup, StringComparison.Ordinal));
        await EnterAsync(layout, "2580");
        Locked(layout, false);

        // The time is a setting: at once, or up to ten minutes.
        more = LoadedMore(app);
        Wait(more, "Lock the app");
        Assert.Equal(["At once when I leave the app", "After 1 minute", "After 2 minutes", "After 5 minutes", "After 10 minutes"],
            more.FindAll("#lock-after option").Select(o => o.TextContent));
        Set(more, "#lock-after", "10");
        more.WaitForAssertion(() => Assert.Equal((10, "10"), (appLock.Minutes, phone.Stored.GetValueOrDefault(AppLock.AfterKey))));
        phone.LeaveFor(TimeSpan.FromMinutes(9));
        Locked(layout, false);
        phone.LeaveFor(TimeSpan.FromMinutes(10));
        Locked(layout, true);
        await EnterAsync(layout, "2580");
        Locked(layout, false);
        Set(more, "#lock-after", "0");
        more.WaitForAssertion(() => Assert.Equal(0, appLock.Minutes));
        phone.LeaveFor(TimeSpan.Zero);
        Locked(layout, true);
        await appLock.SetMinutesAsync(7); // Not one of the choices.
        Assert.Equal(0, appLock.Minutes);

        // Too many wrong codes: the app makes the person wait, longer each time, and the right code does not help meanwhile.
        for (var i = 0; i < AppLock.FreeAttempts; i++)
        {
            await EnterAsync(layout, "1111");
        }

        layout.WaitForAssertion(() => Assert.Contains("Too many wrong attempts. Try again in 30 seconds.", layout.Markup, StringComparison.Ordinal));
        Assert.False(await appLock.UnlockAsync("2580"));
        phone.Clock.Advance(TimeSpan.FromSeconds(31));
        Assert.False(await appLock.UnlockAsync("1111"));
        Assert.InRange(appLock.WaitSeconds, 55, 60);
        // The count survives closing the app.
        using (var restarted = new AppLock(phone, phone.Clock))
        {
            await restarted.StartAsync();
            await restarted.StartAsync();
            Assert.True(restarted.IsLocked);
            Assert.InRange(restarted.WaitSeconds, 55, 60);
            Assert.Equal(0, restarted.Minutes);
        }

        phone.Clock.Advance(TimeSpan.FromSeconds(61));
        await EnterAsync(layout, "2580");
        Locked(layout, false);
        Assert.False(phone.Stored.ContainsKey(AppLock.FailsKey));

        // Fingerprint or face: only on a phone that has one, and only after it recognised the person once.
        more = LoadedMore(app);
        Wait(more, "To open the app with your fingerprint or face, set one up in the phone's settings first.");
        Assert.False(await appLock.SetBiometricsAsync(true, "Unlock Cantibeam", "Cancel"));
        phone.HasBiometrics = true;
        more = LoadedMore(app);
        Wait(more, "Turn on fingerprint or face");
        phone.Recognised = false;
        Click(more, "Turn on fingerprint or face");
        Wait(more, "Your fingerprint or face was not recognised.");
        Assert.False(appLock.UseBiometrics);
        phone.Recognised = true;
        Click(more, "Turn on fingerprint or face");
        Wait(more, "Turn off fingerprint or face");
        Assert.True(appLock.UseBiometrics);

        // The lock asks for it by itself; a finger that is not recognised leaves the PIN code.
        var prompts = phone.BiometricPrompts;
        phone.Recognised = false;
        phone.LeaveFor(TimeSpan.Zero);
        Locked(layout, true);
        layout.WaitForAssertion(() => Assert.Equal(prompts + 1, phone.BiometricPrompts));
        Locked(layout, true);
        phone.Recognised = true;
        layout.FindAll("button").Single(b => b.TextContent.Trim() == "Use fingerprint or face").Click();
        Locked(layout, false);
        phone.LeaveFor(TimeSpan.Zero);
        Locked(layout, false); // Recognised at once.
        Assert.Equal(prompts + 3, phone.BiometricPrompts);

        // A notification that is tapped while the app is locked opens its page after the lock.
        phone.Recognised = false;
        phone.LeaveFor(TimeSpan.Zero);
        Locked(layout, true);
        phone.Tap("notes");
        Assert.DoesNotContain("/notes", Address(app), StringComparison.Ordinal);
        await EnterAsync(layout, "2580");
        await UntilAsync(() => Task.FromResult(Address(app).EndsWith("/notes", StringComparison.Ordinal)));

        // Turning it off again, and removing the lock with the PIN code.
        more = LoadedMore(app);
        Click(more, "Turn off fingerprint or face");
        Wait(more, "Turn on fingerprint or face");
        Assert.False(phone.Stored.ContainsKey(AppLock.BiometricsKey));
        Assert.False(await appLock.UnlockWithBiometricsAsync("Unlock Cantibeam", "Cancel"));
        async Task RemoveAsync(string pin)
        {
            Set(more, "#pin-current", pin);
            more.WaitForAssertion(() => more.Find("#pin-current").Closest("form")!.Submit());
            await Task.CompletedTask;
        }

        await RemoveAsync("9999");
        Wait(more, "Wrong PIN code.");
        Assert.True(appLock.IsSet);
        await RemoveAsync("2580");
        Wait(more, "The PIN code was removed.");
        Assert.False(appLock.IsSet);
        Assert.False(phone.Stored.ContainsKey(AppLock.PinKey));
        phone.LeaveFor(TimeSpan.FromHours(1));
        Locked(layout, false);
        Assert.False(await appLock.UnlockAsync("2580"));
        Assert.False(await appLock.SetPinAsync("123456789"));
        Assert.True(session.IsLinked);
        await app.DisposeAsync();
    }

    [Fact]
    public async Task A_locked_app_starts_locked_and_a_forgotten_pin_code_means_signing_out()
    {
        await using var web = await WebFixture.CreateAsync();
        var (first, phone, _) = await LinkedAsync(web);
        var appLock = first.Services.GetRequiredService<AppLock>();
        await appLock.StartAsync();
        Assert.True(await appLock.SetPinAsync("246810"));
        phone.HasBiometrics = true;
        Assert.True(await appLock.SetBiometricsAsync(true, "Unlock Cantibeam", "Cancel"));
        await first.DisposeAsync();

        // The app is started again: locked, with no page behind it. Too many wrong codes here as well.
        phone.Recognised = false;
        var (app, _, session) = AppOn(web, phone);
        await using var _1 = app;
        var layout = Layout(app);
        Locked(layout, true);
        Assert.True(app.Services.GetRequiredService<AppLock>().UseBiometrics);

        // Forgotten: signing out removes the lock and the link; the portal keeps everything.
        Click(layout, "Forgot your PIN code?");
        layout.WaitForAssertion(() => Assert.Contains("Sign out to remove the PIN code.", layout.Markup, StringComparison.Ordinal));
        Click(layout, "Cancel");
        Click(layout, "Forgot your PIN code?");
        Click(layout, "Yes, sign out");
        // Nothing is drawn again after the move, so this looks at the address itself.
        await UntilAsync(() => Task.FromResult(Address(app).EndsWith("/welcome", StringComparison.Ordinal)));
        Assert.False(session.IsLinked);
        Assert.False(app.Services.GetRequiredService<AppLock>().IsSet);
        Assert.False(phone.Stored.ContainsKey(AppLock.PinKey));
        Assert.False(phone.Stored.ContainsKey(AppLock.BiometricsKey));
        layout.WaitForAssertion(() => Assert.Contains("The page itself", layout.Markup, StringComparison.Ordinal));
    }
}
