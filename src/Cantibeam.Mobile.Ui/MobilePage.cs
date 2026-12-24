using Cantibeam.Mobile.Ui.Services;
using Cantibeam.Sync.Client;
using Microsoft.AspNetCore.Components;

namespace Cantibeam.Mobile.Ui;

/// <summary>
/// What every page of the app shares: the session, translating, and running a portal call so that a refusal shows
/// its reason and a link the portal no longer accepts leads back to the welcome page.
/// </summary>
public abstract class MobilePage : ComponentBase
{
    [Inject]
    protected MobileSession Session { get; set; } = null!;

    [Inject]
    protected MobileText Text { get; set; } = null!;

    [Inject]
    protected NavigationManager Navigation { get; set; } = null!;

    /// <summary>Why the last action did not work.</summary>
    protected string? Error { get; set; }

    /// <summary>What the last action did, when that is worth saying.</summary>
    protected string? Done { get; set; }

    /// <summary>True while a portal call runs; buttons wait for it.</summary>
    protected bool Busy { get; private set; }

    /// <summary>True once the page's first load ended, well or not.</summary>
    protected bool Loaded { get; private set; }

    /// <summary>The client of the member API; pages that need a link only run when there is one.</summary>
    protected MemberClient Client => Session.Client!;

    /// <summary>False for the pages that work without a link.</summary>
    protected virtual bool NeedsLink => true;

    protected string T(string english) => Text.T(english);

    protected string F(string english, params object?[] args) => Text.F(english, args);

    /// <summary>A day as "Sun 7 Mar".</summary>
    protected string Day(DateOnly date) => date.ToString("ddd d MMM", Text.Culture);

    /// <summary>A day in full, with the year.</summary>
    protected string LongDay(DateOnly date) => date.ToString("D", Text.Culture);

    /// <summary>A moment as a short day and time, in the phone's time zone.</summary>
    protected string Moment(DateTimeOffset moment) => moment.ToLocalTime().ToString("g", Text.Culture);

    protected override async Task OnInitializedAsync()
    {
        await Session.StartAsync();
        if (NeedsLink && !Session.IsLinked)
        {
            Navigation.NavigateTo("welcome");
            return;
        }

        await RunAsync(LoadAsync);
        Loaded = true;
    }

    /// <summary>Reads what the page shows.</summary>
    protected virtual Task LoadAsync() => Task.CompletedTask;

    /// <summary>
    /// Runs a portal call. True when it worked; otherwise <see cref="Error"/> says why, or the app goes back to the
    /// welcome page when the portal no longer accepts it.
    /// </summary>
    protected async Task<bool> RunAsync(Func<Task> work, string? done = null)
    {
        ArgumentNullException.ThrowIfNull(work);
        Busy = true;
        Error = null;
        Done = null;
        try
        {
            await work();
            Done = done is null ? null : T(done);
            return true;
        }
        catch (PortalClientException ex) when (ex.Failure == PortalFailure.Unlinked)
        {
            await Session.ForgetAsync();
            Navigation.NavigateTo("welcome");
            return false;
        }
        catch (PortalClientException ex)
        {
            Error = T(ex.Message);
            return false;
        }
        finally
        {
            Busy = false;
        }
    }
}
