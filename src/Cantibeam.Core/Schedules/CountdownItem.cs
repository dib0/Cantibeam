using System.Globalization;

namespace Cantibeam.Core.Schedules;

/// <summary>
/// A countdown: either a duration that starts when the item goes live, or a time of day to count
/// down to ("the service starts at 10:00"). <see cref="Text"/> may contain {time} where the remaining
/// time goes; without it the time is shown on its own line below the text.
/// </summary>
public sealed record CountdownSpec
{
    public const string TimePlaceholder = "{time}";

    public TimeSpan? Duration { get; init; }

    public TimeOnly? Until { get; init; }

    public string Text { get; init; } = "The service starts in {time}";

    /// <summary>Shown when the countdown reaches zero; empty shows 0:00.</summary>
    public string FinishedText { get; init; } = string.Empty;

    /// <param name="started">When the countdown went live; null shows the full duration (a preview).</param>
    public TimeSpan Remaining(DateTime? started, DateTime now)
    {
        if (Until is { } until)
        {
            var target = now.Date + until.ToTimeSpan();
            return target > now ? target - now : TimeSpan.Zero;
        }

        var duration = Duration ?? TimeSpan.Zero;
        if (started is not { } start)
        {
            return duration;
        }

        var left = start + duration - now;
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    /// <summary>The lines to show for a remaining time.</summary>
    public IReadOnlyList<string> Lines(TimeSpan remaining)
    {
        if (remaining <= TimeSpan.Zero && !string.IsNullOrWhiteSpace(FinishedText))
        {
            return FinishedText.ReplaceLineEndings("\n").Split('\n');
        }

        var time = FormatTime(remaining);
        var text = Text ?? string.Empty;
        if (text.Contains(TimePlaceholder, StringComparison.OrdinalIgnoreCase))
        {
            return text.Replace(TimePlaceholder, time, StringComparison.OrdinalIgnoreCase).ReplaceLineEndings("\n").Split('\n');
        }

        return string.IsNullOrWhiteSpace(text) ? [time] : [.. text.ReplaceLineEndings("\n").Split('\n'), time];
    }

    /// <summary>"4:05" under an hour, "1:04:05" above; seconds round up so 0:00 means done.</summary>
    public static string FormatTime(TimeSpan remaining)
    {
        var seconds = (long)Math.Ceiling(Math.Max(0, remaining.TotalSeconds));
        var t = TimeSpan.FromSeconds(seconds);
        return t.TotalHours >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{t.Minutes}:{t.Seconds:00}");
    }
}

public sealed class CountdownItem(string title, CountdownSpec spec) : ScheduleItem, INamedItem
{
    public string Name { get; set; } = title;

    public CountdownSpec Spec { get; set; } = spec;

    public override ScheduleItemKind Kind => ScheduleItemKind.Countdown;

    public override bool CanEnd => true;

    public override string Title => Name;

    public override IReadOnlyList<Slide> BuildSlides(SlideOptions options) =>
        [new Slide { Label = Title, Lines = Spec.Lines(Spec.Remaining(null, DateTime.Now)), Countdown = Spec }];
}
