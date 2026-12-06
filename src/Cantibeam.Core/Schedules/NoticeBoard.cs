using System.Collections.ObjectModel;

namespace Cantibeam.Core.Schedules;

/// <summary>A message scrolled across the bottom of the projector over whatever is live.</summary>
public sealed class Notice(string text, int repeats)
{
    public Guid Id { get; } = Guid.NewGuid();

    public string Text { get; } = text;

    /// <summary>How many times it scrolls past; 0 keeps it until removed.</summary>
    public int Repeats { get; } = Math.Max(0, repeats);

    public int Passes { get; internal set; }

    public string Summary => Repeats == 0 ? $"{Text}  ({CoreText.T("until removed")})" : $"{Text}  ({Passes}/{Repeats})";

    public override string ToString() => Summary;
}

/// <summary>
/// The notices waiting to be shown. They take turns: after one pass of the current notice the next
/// one scrolls, and a notice that has scrolled its number of times is removed.
/// </summary>
public sealed class NoticeBoard
{
    private int _index;

    public ObservableCollection<Notice> Notices { get; } = [];

    public Notice? Current => Notices.Count == 0 ? null : Notices[Math.Min(_index, Notices.Count - 1)];

    /// <summary>Raised when the current notice changes or one is added or removed.</summary>
    public event EventHandler? Changed;

    public Notice Add(string text, int repeats)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        var notice = new Notice(text.ReplaceLineEndings(" ").Trim(), repeats);
        Notices.Add(notice);
        Changed?.Invoke(this, EventArgs.Empty);
        return notice;
    }

    public void Remove(Notice notice)
    {
        var index = Notices.IndexOf(notice);
        if (index < 0)
        {
            return;
        }

        Notices.RemoveAt(index);
        if (index < _index)
        {
            _index--;
        }

        if (_index >= Notices.Count)
        {
            _index = 0;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        Notices.Clear();
        _index = 0;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Called when the current notice has scrolled past once.</summary>
    public void CompletePass(Notice notice)
    {
        ArgumentNullException.ThrowIfNull(notice);
        if (!ReferenceEquals(notice, Current))
        {
            return;
        }

        notice.Passes++;
        if (notice.Repeats > 0 && notice.Passes >= notice.Repeats)
        {
            Remove(notice);
            return;
        }

        _index = Notices.Count == 0 ? 0 : (_index + 1) % Notices.Count;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
