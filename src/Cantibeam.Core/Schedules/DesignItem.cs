using System.Globalization;
using System.Text.Json.Nodes;
using Cantibeam.Core.Themes;

namespace Cantibeam.Core.Schedules;

public enum DesignKind
{
    Text,
    Picture,
    Rectangle,
    Ellipse,
    Line,
}

/// <summary>
/// One thing on a slide of your own: a text box, picture or shape. Places and sizes are in percent of the screen,
/// so a slide looks the same on every projector. A line runs from the top left to the bottom right of its box.
/// </summary>
public sealed record DesignElement(DesignKind Kind)
{
    /// <summary>The smallest width and height, in percent.</summary>
    public const double MinSize = 1;

    public double X { get; init; } = 25;

    public double Y { get; init; } = 35;

    public double Width { get; init; } = 50;

    public double Height { get; init; } = 30;

    /// <summary>What a text box says.</summary>
    public string Text { get; init; } = string.Empty;

    /// <summary>The font of a text box; empty uses the theme's.</summary>
    public string FontFamily { get; init; } = string.Empty;

    /// <summary>The font size (pt at 1080p); text that does not fit its box is made smaller.</summary>
    public double FontSize { get; init; } = 60;

    public bool Bold { get; init; }

    public bool Italic { get; init; }

    public TextAlign Align { get; init; } = TextAlign.Center;

    /// <summary>The colour of the text, or of the outline of a shape.</summary>
    public ThemeColor Color { get; init; } = ThemeColor.White;

    /// <summary>The colour inside a shape or behind a text box; transparent for none.</summary>
    public ThemeColor Fill { get; init; } = new(0, 0, 0, 0);

    /// <summary>The width of a line or outline (pixels at 1080p); 0 for no outline.</summary>
    public double LineWidth { get; init; }

    /// <summary>The picture file.</summary>
    public string Path { get; init; } = string.Empty;

    /// <summary>The name the picture had when it was chosen; a schedule file stores media under made-up names.</summary>
    public string FileName { get; init; } = string.Empty;

    /// <summary>The same thing with every number in the range that can be shown.</summary>
    public DesignElement Clean()
    {
        var width = Between(Width, MinSize, 100);
        var height = Between(Height, MinSize, 100);
        return this with
        {
            Width = width,
            Height = height,
            X = Between(X, 0, 100 - width),
            Y = Between(Y, 0, 100 - height),
            FontSize = Between(FontSize, 8, 400),
            LineWidth = Between(LineWidth, 0, 60),
        };
    }

    private static double Between(double value, double low, double high) => double.IsFinite(value) ? Math.Clamp(value, low, high) : low;
}

/// <summary>One slide of your own: its elements from back to front, over the theme's background or a colour.</summary>
public sealed record DesignPage(IReadOnlyList<DesignElement> Elements)
{
    /// <summary>A colour instead of the theme's background; null keeps the theme's.</summary>
    public ThemeColor? Background { get; init; }

    /// <summary>The words on the slide, from top to bottom, for the lists, the stage view and the phones.</summary>
    public IReadOnlyList<string> Lines =>
        [.. Elements.Where(e => e.Kind == DesignKind.Text).OrderBy(e => e.Y).ThenBy(e => e.X).SelectMany(e => e.Text.ReplaceLineEndings("\n").Split('\n')).Where(l => !string.IsNullOrWhiteSpace(l))];
}

/// <summary>Slides made in Cantibeam itself, with text boxes, pictures and shapes anywhere on the screen.</summary>
public sealed class DesignItem(string title, IReadOnlyList<DesignPage> pages) : TimedItem, INamedItem
{
    public const int MaxPages = 100;
    public const int MaxElements = 100;

    public string Name { get; set; } = title;

    public IReadOnlyList<DesignPage> Pages { get; set; } = pages;

    public override ScheduleItemKind Kind => ScheduleItemKind.Design;

    public override string Title => Name;

    public override IReadOnlyList<string> Files => [.. Pictures.Select(e => e.Path).Distinct()];

    private IEnumerable<DesignElement> Pictures => Pages.SelectMany(p => p.Elements).Where(e => e.Kind == DesignKind.Picture && e.Path.Length > 0);

    /// <summary>The name the picture at <paramref name="path"/> had when it was chosen.</summary>
    public string? NameOf(string path) => Pictures.FirstOrDefault(e => e.Path == path)?.FileName is { Length: > 0 } name ? name : null;

    public override IReadOnlyList<Slide> BuildSlides(SlideOptions options) =>
        [.. Pages.Select((p, i) => new Slide { Label = CoreText.F("Slide {0}", i + 1), Lines = p.Lines, IsProse = true, Design = p })];

    internal static JsonArray Save(IReadOnlyList<DesignPage> pages, Func<string, string> media) =>
        new([.. pages.Select(p => (JsonNode?)Page(p, media))]);

    private static JsonObject Page(DesignPage page, Func<string, string> media)
    {
        var o = new JsonObject { ["elements"] = new JsonArray([.. page.Elements.Select(e => (JsonNode?)Element(e, media))]) };
        if (page.Background is { } background)
        {
            o["background"] = background.ToString();
        }

        return o;
    }

    private static JsonObject Element(DesignElement e, Func<string, string> media)
    {
        var o = new JsonObject
        {
            ["kind"] = e.Kind.ToString(), ["x"] = Math.Round(e.X, 3), ["y"] = Math.Round(e.Y, 3), ["width"] = Math.Round(e.Width, 3), ["height"] = Math.Round(e.Height, 3),
            ["color"] = e.Color.ToString(), ["fill"] = e.Fill.ToString(), ["line"] = e.LineWidth,
        };
        if (e.Kind == DesignKind.Text)
        {
            (o["text"], o["font"], o["size"], o["bold"], o["italic"], o["align"]) = (e.Text, e.FontFamily, e.FontSize, e.Bold, e.Italic, e.Align.ToString());
        }
        else if (e.Kind == DesignKind.Picture && e.Path.Length > 0)
        {
            (o["path"], o["name"]) = (media(e.Path), e.FileName);
        }

        return o;
    }

    internal static IReadOnlyList<DesignPage> Load(JsonArray? pages, Func<string, string> media) =>
        [.. (pages ?? []).OfType<JsonObject>().Take(MaxPages).Select(p => new DesignPage(
            [.. (p["elements"] as JsonArray ?? []).OfType<JsonObject>().Take(MaxElements).Select(e => Element(e, media)).OfType<DesignElement>()])
        {
            Background = ThemeColor.TryParse(Text(p, "background"), out var background) ? background : null,
        })];

    private static DesignElement? Element(JsonObject o, Func<string, string> media)
    {
        if (!Enum.TryParse<DesignKind>(Text(o, "kind"), out var kind) || !Enum.IsDefined(kind))
        {
            return null; // Made by a newer Cantibeam.
        }

        var blank = new DesignElement(kind);
        return (blank with
        {
            X = Number(o, "x", blank.X), Y = Number(o, "y", blank.Y), Width = Number(o, "width", blank.Width), Height = Number(o, "height", blank.Height),
            Color = ThemeColor.Parse(Text(o, "color"), blank.Color), Fill = ThemeColor.Parse(Text(o, "fill"), blank.Fill), LineWidth = Number(o, "line", 0),
            Text = Text(o, "text") ?? string.Empty, FontFamily = Text(o, "font") ?? string.Empty, FontSize = Number(o, "size", blank.FontSize),
            Bold = Flag(o, "bold"), Italic = Flag(o, "italic"),
            Align = Enum.TryParse<TextAlign>(Text(o, "align"), out var align) && Enum.IsDefined(align) ? align : blank.Align,
            Path = Text(o, "path") is { Length: > 0 } path ? media(path) : string.Empty,
            FileName = Text(o, "name") ?? string.Empty,
        }).Clean();
    }

    private static string? Text(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;

    private static bool Flag(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue<bool>(out var flag) && flag;

    private static double Number(JsonObject o, string name, double fallback) =>
        o[name] is JsonValue v && double.TryParse(v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : fallback;
}
