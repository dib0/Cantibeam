using System.Collections.ObjectModel;
using Cantibeam.Core.Schedules;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cantibeam.App.ViewModels;

/// <summary>Something that went wrong, when, and the schedule item it is about (if any).</summary>
public sealed record ProblemEntry(DateTime Time, string Message, ScheduleItem? Item)
{
    public string TimeText => Time.ToString("t", System.Globalization.CultureInfo.CurrentCulture);

    public string? ItemTitle => Item?.Title;
}

/// <summary>
/// The problems of this session, newest first, so one is not lost when the status line shows the next
/// message. The list keeps the last <see cref="MaxEntries"/>; the same problem twice in a row is kept once.
/// </summary>
public sealed partial class ProblemList : ObservableObject
{
    public const int MaxEntries = 100;

    public ProblemList() => Entries.CollectionChanged += (_, _) =>
    {
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(HasProblems));
        ClearCommand.NotifyCanExecuteChanged();
    };

    public ObservableCollection<ProblemEntry> Entries { get; } = [];

    public int Count => Entries.Count;

    public bool HasProblems => Entries.Count > 0;

    public void Report(string message, ScheduleItem? item = null)
    {
        if (string.IsNullOrWhiteSpace(message)
            || (Entries.Count > 0 && Entries[0].Message == message && ReferenceEquals(Entries[0].Item, item)))
        {
            return;
        }

        Entries.Insert(0, new ProblemEntry(DateTime.Now, message, item));
        while (Entries.Count > MaxEntries)
        {
            Entries.RemoveAt(Entries.Count - 1);
        }
    }

    [RelayCommand(CanExecute = nameof(HasProblems))]
    private void Clear() => Entries.Clear();
}
