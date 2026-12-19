using System.Net;

namespace Cantibeam.App.Services;

/// <summary>A question from the congregation, sent from a phone.</summary>
public sealed record Question(string Text, string Name, DateTime At);

public enum AskResult
{
    Received,

    /// <summary>The operator takes no questions now.</summary>
    Closed,

    /// <summary>This phone sent one a moment ago, or very many.</summary>
    TooFast,

    /// <summary>Nothing was asked.</summary>
    Empty,
}

/// <summary>
/// Takes questions from the phones and passes them to the operator, who decides what is shown. Anyone on the network
/// can send one, so the length and the number per phone are limited. Called from the web server's threads.
/// </summary>
public sealed class QuestionBoard
{
    public const int MaxText = 300;
    public const int MaxName = 40;

    /// <summary>The most questions one phone can send in an hour.</summary>
    public const int MaxPerHour = 20;

    /// <summary>The most questions kept for the operator to look at.</summary>
    public const int MaxWaiting = 500;

    public static readonly TimeSpan Pause = TimeSpan.FromSeconds(10);

    private readonly Lock _gate = new();
    private readonly Dictionary<IPAddress, (DateTime Last, DateTime Since, int Count)> _senders = [];
    private int _waiting;

    /// <summary>Whether questions are taken now.</summary>
    public bool IsOpen { get; set; }

    /// <summary>A question came in; raised on a thread of the web server.</summary>
    public event Action<Question>? Received;

    /// <summary>Says how many questions the operator still has, so the board can be full.</summary>
    public void SetWaiting(int count)
    {
        lock (_gate)
        {
            _waiting = count;
        }
    }

    public AskResult Ask(string? text, string? name, IPAddress from, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(from);
        if (!IsOpen)
        {
            return AskResult.Closed;
        }

        var question = new Question(Clean(text, MaxText), Clean(name, MaxName), now);
        if (question.Text.Length == 0)
        {
            return AskResult.Empty;
        }

        lock (_gate)
        {
            if (_senders.Count > 5000)
            {
                _senders.Clear();
            }

            var known = _senders.TryGetValue(from, out var sender);
            if (known && now - sender.Since > TimeSpan.FromHours(1))
            {
                known = false;
            }

            if (_waiting >= MaxWaiting || known && (now - sender.Last < Pause || sender.Count >= MaxPerHour))
            {
                return AskResult.TooFast;
            }

            _senders[from] = (now, known ? sender.Since : now, known ? sender.Count + 1 : 1);
            _waiting++;
        }

        Received?.Invoke(question);
        return AskResult.Received;
    }

    // One line of plain text: braces could be read as {clock} or formatting on a slide.
    private static string Clean(string? text, int max)
    {
        var plain = string.Join(' ', new string([.. (text ?? string.Empty).Select(c => c switch { '{' => '(', '}' => ')', _ => char.IsControl(c) || char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.Format ? ' ' : c })])
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (plain.Length <= max)
        {
            return plain;
        }

        // Not through the middle of an emoji.
        return plain[..(char.IsHighSurrogate(plain[max - 1]) ? max - 1 : max)];
    }
}
