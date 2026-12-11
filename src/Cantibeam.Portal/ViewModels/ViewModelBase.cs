using Cantibeam.Portal.Infrastructure;
using Cantibeam.Portal.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.Portal.ViewModels;

/// <summary>
/// The common part of the portal's view models: who is signed in, whether work is running, and the outcome of the
/// last action as a translated message. Pages bind to the properties and re-render on <c>PropertyChanged</c>.
/// </summary>
public abstract partial class ViewModelBase(CurrentUser user) : ObservableObject
{
    /// <summary>True while an action runs; pages disable their buttons.</summary>
    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    /// <summary>The error of the last action, translated; null when it went well.</summary>
    [ObservableProperty]
    public partial string? Error { get; set; }

    /// <summary>A short confirmation of the last action, translated.</summary>
    [ObservableProperty]
    public partial string? Status { get; set; }

    /// <summary>The signed-in user.</summary>
    protected CurrentUser User { get; } = user;

    /// <summary>
    /// Runs an action: sets <see cref="IsBusy"/>, clears old messages, and turns a refusal by the services into
    /// <see cref="Error"/> instead of a broken page. Returns true when the action succeeded.
    /// </summary>
    protected async Task<bool> RunAsync(Func<Guid, Task> action, string? done = null)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (IsBusy)
        {
            return false;
        }

        IsBusy = true;
        Error = null;
        Status = null;
        try
        {
            await action(await User.IdAsync().ConfigureAwait(false)).ConfigureAwait(false);
            Status = done is null ? null : PortalText.T(done);
            return true;
        }
        catch (PortalException ex)
        {
            Error = PortalText.Message(ex);
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
