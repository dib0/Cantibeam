using Cantibeam.Core.Storage;
using Cantibeam.Portal.Infrastructure;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Library;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.Portal.ViewModels;

/// <summary>Which songs were sung, from the usage that linked apps send (for copyright reporting).</summary>
public sealed partial class StatisticsViewModel(CurrentUser user, LibraryService library, PortalDb portal) : ViewModelBase(user)
{
    [ObservableProperty]
    public partial DateOnly From { get; set; }

    [ObservableProperty]
    public partial DateOnly To { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<SongUsageSummary> Report { get; set; } = [];

    /// <summary>The link that downloads the report as CSV.</summary>
    public string CsvUrl => $"/download/usage?from={From:yyyy-MM-dd}&to={To:yyyy-MM-dd}";

    /// <summary>Starts with the last twelve months.</summary>
    public Task InitializeAsync()
    {
        To = DateOnly.FromDateTime(portal.Now.UtcDateTime);
        From = To.AddYears(-1).AddDays(1);
        return LoadAsync();
    }

    public Task LoadAsync()
    {
        if (To < From)
        {
            Error = PortalText.T("The end date must not be before the start date.");
            return Task.CompletedTask;
        }

        OnPropertyChanged(nameof(CsvUrl));
        return RunAsync(async id => Report = await library.UsageAsync(id,
            new DateTimeOffset(From.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero),
            new DateTimeOffset(To.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero)).ConfigureAwait(false));
    }
}
