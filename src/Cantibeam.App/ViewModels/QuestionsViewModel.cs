using System.Collections.ObjectModel;
using Avalonia.Threading;
using Cantibeam.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cantibeam.App.ViewModels;

/// <summary>A question in the operator's list.</summary>
public sealed partial class QuestionRow(Question question) : ObservableObject
{
    public Question Question { get; } = question;

    public string Text => Question.Text;

    /// <summary>Who asked and when: "Anna, 10:42".</summary>
    public string From => (Question.Name.Length > 0 ? Question.Name + ", " : string.Empty) + Question.At.ToString("HH:mm", System.Globalization.CultureInfo.CurrentCulture);

    /// <summary>Marked to come back to; those are at the top.</summary>
    [ObservableProperty]
    public partial bool IsKept { get; set; }

    /// <summary>It has been on the projector.</summary>
    [ObservableProperty]
    public partial bool WasShown { get; set; }
}

/// <summary>
/// The questions of the congregation: nothing is shown until the operator shows it. They are kept in memory only and
/// are gone when the program closes.
/// </summary>
public sealed partial class QuestionsViewModel : ViewModelBase
{
    private readonly QuestionBoard _board;
    private readonly Action<Question> _show;
    private readonly Action<string> _addInvitation;

    /// <param name="show">Puts a question live.</param>
    /// <param name="addInvitation">Adds a slide with the QR code of an address to the schedule.</param>
    public QuestionsViewModel(QuestionBoard board, Action<Question> show, Action<string> addInvitation)
    {
        _board = board;
        _show = show;
        _addInvitation = addInvitation;
        _board.Received += question => Dispatcher.UIThread.Post(() => Add(question));
    }

    public ObservableCollection<QuestionRow> Rows { get; } = [];

    /// <summary>Whether the phones can send questions.</summary>
    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    /// <summary>The address of the question page; null while the lyrics page is off.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status))]
    [NotifyCanExecuteChangedFor(nameof(AddInvitationCommand))]
    public partial string? Address { get; set; }

    /// <summary>How many questions were not shown yet, for the toolbar.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNew))]
    public partial int NewCount { get; private set; }

    public bool HasNew => NewCount > 0;

    public string Status => Address is { } address
        ? Loc.F("The page for phones: {0}", address)
        : Loc.T("Phones cannot reach Cantibeam yet: turn on the lyrics page in Options, Network.");

    partial void OnIsOpenChanged(bool value) => _board.IsOpen = value;

    private void Add(Question question)
    {
        Rows.Add(new QuestionRow(question));
        Count();
    }

    private void Count()
    {
        NewCount = Rows.Count(r => !r.WasShown);
        _board.SetWaiting(Rows.Count);
        RemoveAllCommand.NotifyCanExecuteChanged();
        RemoveShownCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void Show(QuestionRow? row)
    {
        if (row is not null)
        {
            row.WasShown = true;
            _show(row.Question);
            Count();
        }
    }

    /// <summary>Marks a question to come back to, and puts it below the others that are marked.</summary>
    [RelayCommand]
    private void Keep(QuestionRow? row)
    {
        if (row is null)
        {
            return;
        }

        row.IsKept = !row.IsKept;
        Rows.Move(Rows.IndexOf(row), Rows.Count(r => r.IsKept && r != row));
    }

    [RelayCommand]
    private void Remove(QuestionRow? row)
    {
        if (row is not null && Rows.Remove(row))
        {
            Count();
        }
    }

    private bool HasShown => Rows.Any(r => r.WasShown);

    [RelayCommand(CanExecute = nameof(HasShown))]
    private void RemoveShown()
    {
        foreach (var row in Rows.Where(r => r.WasShown).ToArray())
        {
            Rows.Remove(row);
        }

        Count();
    }

    private bool HasAny => Rows.Count > 0;

    [RelayCommand(CanExecute = nameof(HasAny))]
    private void RemoveAll()
    {
        Rows.Clear();
        Count();
    }

    private bool HasAddress => Address is not null;

    [RelayCommand(CanExecute = nameof(HasAddress))]
    private void AddInvitation() => _addInvitation(Address!);
}
