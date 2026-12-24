using Cantibeam.Portal.Infrastructure;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Administration;
using Microsoft.AspNetCore.Components;

namespace Cantibeam.Portal.Components.Admin;

/// <summary>
/// The common part of the administration pages: the signed-in administrator, the services, and the outcome of the
/// last action as a translated message.
/// </summary>
public abstract class AdminPage : ComponentBase
{
    [Inject]
    protected AdminContext Admin { get; set; } = default!;

    [Inject]
    protected PortalAdministration Administration { get; set; } = default!;

    [CascadingParameter]
    protected HttpContext HttpContext { get; set; } = default!;

    /// <summary>The error of the last action, translated; null when it went well.</summary>
    protected string? Error { get; set; }

    /// <summary>A short confirmation of the last action, translated.</summary>
    protected string? Status { get; set; }

    /// <summary>True when the organisation or account of the page does not exist (any more).</summary>
    protected bool Missing { get; private set; }

    protected CancellationToken Aborted => HttpContext.RequestAborted;

    /// <summary>
    /// Runs an action and turns a refusal by the services into <see cref="Error"/> instead of a broken page.
    /// Returns true when it succeeded; <paramref name="done"/> is then shown, translated.
    /// </summary>
    protected async Task<bool> ActAsync(Func<Task> action, string? done = null)
    {
        ArgumentNullException.ThrowIfNull(action);
        Error = null;
        Status = null;
        try
        {
            await action();
            Status = done is null ? null : PortalText.T(done);
            return true;
        }
        catch (PortalException ex)
        {
            Missing |= ex.Kind == PortalErrorKind.NotFound;
            Error = PortalText.Message(ex);
            return false;
        }
    }

    /// <summary>A moment in the reader's notation, in the portal's time (UTC).</summary>
    protected static string When(DateTimeOffset moment) =>
        moment.UtcDateTime.ToString("g", System.Globalization.CultureInfo.CurrentCulture) + " UTC";

    /// <summary>A day in the reader's notation.</summary>
    protected static string Day(DateTimeOffset moment) =>
        moment.UtcDateTime.ToString("d", System.Globalization.CultureInfo.CurrentCulture);
}
