namespace Cantibeam.App.Services;

/// <summary>A button above the live picture that can be left out; <paramref name="Id"/> is its Tag in the main window and its name in the settings.</summary>
public sealed record LiveButton(string Id, string Name)
{
    /// <summary>All of them, in the order they stand in.</summary>
    public static IReadOnlyList<LiveButton> All { get; } =
    [
        new("black", Loc.T("Black screen")),
        new("hide-text", Loc.T("Hide content")),
        new("hide-background", Loc.T("Hide background")),
        new("hide-notices", Loc.T("Hide notices")),
        new("captions", Loc.T("Live captions")),
        new("logo", Loc.T("Logo")),
        new("clear", Loc.T("Clear live")),
        new("notices", Loc.T("Notices")),
        new("stage", Loc.T("Stage")),
        new("questions", Loc.T("Questions")),
        new("record", Loc.T("Record the service")),
        new("music", Loc.T("Background music")),
        new("projector", Loc.T("Projector")),
    ];
}
