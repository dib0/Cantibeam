namespace Cantibeam.Core.Settings;

/// <summary>Which picture an NDI source carries.</summary>
public enum NdiPicture
{
    Projector,
    Stage,
    Output2,
}

/// <summary>One NDI source on the network.</summary>
/// <param name="Name">The name receivers list it under.</param>
/// <param name="Transparent">Only the text, without a background.</param>
/// <param name="ReplacesScreen">It stands in for a screen: shown and hidden with the projector, live captions included.</param>
public sealed record NdiSource(string Name, NdiPicture Picture, bool Transparent, bool ReplacesScreen)
{
    /// <summary>The sources the settings ask for.</summary>
    public static IReadOnlyList<NdiSource> For(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var name = string.IsNullOrWhiteSpace(settings.NdiName) ? "Cantibeam" : settings.NdiName.Trim();
        var overNdi = settings.ProjectorScreen == ScreenMatcher.Ndi;
        var sendsOutput2 = settings.NdiEnabled && settings.NdiSendsOutput2;

        // Sending output 2 "instead" gives way when the projector itself goes over NDI: output 2 is then a source of its own.
        var output2 = settings.Output2Screen == ScreenMatcher.Ndi || (overNdi && sendsOutput2);
        var sources = new List<NdiSource>();
        if (overNdi || settings.NdiEnabled)
        {
            // With output 2 as a source of its own, that is the one laid over the cameras: the projector stays whole.
            sources.Add(new(name, sendsOutput2 && !output2 ? NdiPicture.Output2 : NdiPicture.Projector, settings.NdiTransparent && !output2, overNdi));
        }

        if (output2)
        {
            sources.Add(new(name + " Output 2", NdiPicture.Output2, settings.NdiTransparent, ReplacesScreen: true));
        }

        if (settings.StageScreen == ScreenMatcher.Ndi)
        {
            sources.Add(new(name + " Stage", NdiPicture.Stage, Transparent: false, ReplacesScreen: true));
        }

        return sources;
    }
}
