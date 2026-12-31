using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Chat;

namespace Cantibeam.Portal.Infrastructure;

/// <summary>
/// The reports from the chat that still wait for the signed-in owner, for the notice at the top of every page. One
/// for each open page (circuit): the Organisation page tells it when a report was handled, so the notice follows.
/// </summary>
public sealed class OpenReports(CurrentUser user, ChatSafety safety)
{
    /// <summary>How many reports wait; none for a member who is not an owner.</summary>
    public int Count { get; private set; }

    /// <summary>Raised when <see cref="Count"/> changed.</summary>
    public event Action? Changed;

    /// <summary>Counts again.</summary>
    public async Task RefreshAsync()
    {
        int count;
        try
        {
            count = await safety.OpenReportCountAsync(await user.IdAsync().ConfigureAwait(false)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is PortalException or UnauthorizedAccessException)
        {
            // Nobody signed in, or a member who left: nothing to tell.
            count = 0;
        }

        if (count != Count)
        {
            Count = count;
            Changed?.Invoke();
        }
    }
}
