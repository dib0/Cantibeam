using System.Globalization;

namespace Cantibeam.Core.Settings;

/// <summary>What one Stream Deck key does: an action, with a section key, item number or message for some.</summary>
public sealed record StreamDeckKey(string Action, string? Argument = null)
{
    /// <summary>A key that does nothing and stays dark.</summary>
    public static readonly StreamDeckKey None = new("none");

    /// <summary>The key as stored in the settings: "next", "section:C", "item:3", "message:Two minutes".</summary>
    public override string ToString() => string.IsNullOrEmpty(Argument) ? Action : $"{Action}:{Argument}";

    /// <summary>A stored key; anything unknown, or an action without the argument it needs, is <see cref="None"/>.</summary>
    public static StreamDeckKey Parse(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored))
        {
            return None;
        }

        var colon = stored.IndexOf(':', StringComparison.Ordinal);
        var action = (colon < 0 ? stored : stored[..colon]).Trim();
        var argument = colon < 0 ? null : stored[(colon + 1)..].Trim();
        if (!StreamDeckLayout.Actions.Contains(action))
        {
            return None;
        }

        if (!StreamDeckLayout.NeedsArgument(action))
        {
            return new StreamDeckKey(action);
        }

        if (string.IsNullOrEmpty(argument) || action == "item" && ItemNumber(argument) is null)
        {
            return None;
        }

        return new StreamDeckKey(action, argument.Length > StreamDeckLayout.MaxArgumentLength ? argument[..StreamDeckLayout.MaxArgumentLength] : argument);
    }

    /// <summary>For an item key, the item's place in the schedule from 0; null otherwise.</summary>
    public int? ItemIndex => Action == "item" ? ItemNumber(Argument) - 1 : null;

    private static int? ItemNumber(string? argument) =>
        int.TryParse(argument, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number is >= 1 and <= 999 ? number : null;
}

/// <summary>
/// The keys of a Stream Deck used directly by Cantibeam (without the Elgato software), and the layout it starts
/// with: slides and items on the top row, the screen on the second, and the first items of the schedule below.
/// </summary>
public static class StreamDeckLayout
{
    /// <summary>The longest section key or message a key keeps.</summary>
    public const int MaxArgumentLength = 100;

    /// <summary>The actions a key can have, in the order Options offers them.</summary>
    public static IReadOnlyList<string> Actions { get; } =
        ["none", "previous", "next", "previous-item", "next-item", "black", "hide", "background", "notices", "captions", "logo", "clear", "section", "item", "message", "clear-message", "stopwatch", "stopwatch-reset", "stopwatch-restart", "music", "music-play", "music-stop", "music-next", "signal", "transpose-up", "transpose-down", "transpose-reset"];

    /// <summary>Whether an action needs a section key, item number or message.</summary>
    public static bool NeedsArgument(string action) => action is "section" or "item" or "message" or "signal" or "music-play";

    /// <summary>What a schedule item can do when it goes live; nothing that puts something else live.</summary>
    public static IReadOnlyList<string> ItemActions { get; } = ["signal", "music-play", "music-stop", "message", "clear-message", "stopwatch-restart", "stopwatch-reset"];

    /// <summary>The layout a Stream Deck with <paramref name="keys"/> keys starts with.</summary>
    public static IReadOnlyList<StreamDeckKey> Default(int keys)
    {
        string[] stored = keys >= 32
            ?
            [
                "previous-item", "previous", "next", "next-item", "clear", "black", "hide", "logo",
                "section:V1", "section:V2", "section:V3", "section:V4", "section:C", "section:B", "none", "clear-message",
                .. Enumerable.Range(1, 16).Select(i => $"item:{i}"),
            ]
            :
            [
                "previous-item", "previous", "next", "next-item", "clear",
                "black", "hide", "logo", "section:V", "section:C",
                "item:1", "item:2", "item:3", "item:4", "item:5",
            ];
        return [.. Enumerable.Range(0, keys).Select(i => i < stored.Length ? StreamDeckKey.Parse(stored[i]) : StreamDeckKey.None)];
    }

    /// <summary>The keys as set in Options, filled up with the default layout for keys never set.</summary>
    public static IReadOnlyList<StreamDeckKey> For(AppSettings settings, int keys)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var defaults = Default(keys);
        return [.. Enumerable.Range(0, keys).Select(i => i < settings.StreamDeckKeys.Count ? StreamDeckKey.Parse(settings.StreamDeckKeys[i]) : defaults[i])];
    }
}
