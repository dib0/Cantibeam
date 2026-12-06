using System.Collections.ObjectModel;

namespace Cantibeam.Core.Schedules;

/// <summary>The order of service.</summary>
public sealed class Schedule
{
    public ObservableCollection<ScheduleItem> Items { get; } = [];

    /// <summary>The file this schedule was loaded from or saved to, if any.</summary>
    public string? FilePath { get; set; }

    public bool IsModified { get; set; }
}
