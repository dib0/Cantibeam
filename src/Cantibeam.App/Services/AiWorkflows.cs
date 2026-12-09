using Cantibeam.Ai;
using Cantibeam.Core.Settings;
using Cantibeam.Core.Songs;
using Cantibeam.Mcp;

namespace Cantibeam.App.Services;

/// <summary>
/// The work Cantibeam does with the AI service from the options: reading a song from photos, and making a
/// schedule from an order of service. Each asks for its files, shows progress, and reports what went wrong;
/// the caller decides what to do with the result.
/// </summary>
public sealed class AiWorkflows(AppServices services, IDialogService dialogs)
{
    /// <summary>Whether an AI service is set up in the options.</summary>
    public bool IsConfigured => services.Settings.ToAiConfig() is not null;

    /// <summary>The AI service from the options, or null after telling the user to set one up.</summary>
    public async Task<AiConfig?> RequireAsync()
    {
        if (services.Settings.ToAiConfig() is { } config)
        {
            return config;
        }

        await dialogs.ShowMessageAsync(Loc.T("No AI service"), Loc.T("Choose an AI service and enter its API key in Tools > Options > AI first."));
        return null;
    }

    /// <summary>Reads a song from photos, scans or a PDF the user picks; null when cancelled or not read.</summary>
    public async Task<Song?> ReadSongFromPicturesAsync(AiConfig ai)
    {
        var paths = await dialogs.OpenFilesAsync(Loc.F("Choose photos, scans or a PDF of the song (the first {0} pages are read)", SongReader.MaxImages),
            new FileFilter(Loc.T("Pictures and PDF files"), [.. AiImages.PictureExtensions, "*.pdf"]));
        if (paths.Count == 0)
        {
            return null;
        }

        try
        {
            return await dialogs.RunWithProgressAsync(Loc.T("Reading the song"), Loc.T("Preparing the pictures..."), async (step, token) =>
            {
                var images = await AiImages.LoadAsync(paths, token);
                step(Loc.F("Pictures sent to the AI service: {0}. Waiting for the answer...", images.Count));
                return await SongReader.ReadAsync(ai, images, token);
            });
        }
        catch (AiException ex)
        {
            await dialogs.ShowMessageAsync(Loc.T("The song could not be read"), ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Makes a schedule from an order of service (a Word document or a text file) the user picks. Null when
    /// cancelled or when it failed (after saying why); otherwise the schedule, if any, and the AI's report.
    /// </summary>
    public async Task<AssistantResult?> BuildScheduleAsync(AiConfig ai)
    {
        var path = await dialogs.OpenFileAsync(Loc.T("Choose the order of service"), new FileFilter(Loc.T("Word documents and text files"), "*.docx", "*.txt"));
        if (path is null)
        {
            return null;
        }

        var library = new CantibeamLibrary(services.Paths, services.Songs, () => Task.FromResult(services.Bibles), () => services.Settings);
        var language = Loc.Languages.FirstOrDefault(l => l.Code == Loc.Current)?.Name ?? "English";
        try
        {
            return await dialogs.RunWithProgressAsync(Loc.T("Making the schedule"), Loc.T("Reading the order of service..."), async (step, token) =>
            {
                var text = string.Equals(Path.GetExtension(path), ".docx", StringComparison.OrdinalIgnoreCase)
                    ? await WordDocumentReader.ReadAsync(path, token)
                    : await File.ReadAllTextAsync(path, token);
                if (string.IsNullOrWhiteSpace(text))
                {
                    throw new AiException(Loc.T("The order of service is empty."));
                }

                step(Loc.T("Asking the AI service..."));
                var progress = new Progress<AssistantStep>(s => step(DescribeStep(s)));
                return await ScheduleAssistant.BuildAsync(ai, library, text, language, progress, token);
            });
        }
        catch (AiException ex)
        {
            await dialogs.ShowMessageAsync(Loc.T("The schedule could not be made"), ex.Message);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Xml.XmlException)
        {
            await dialogs.ShowMessageAsync(Loc.T("The order of service could not be read"), ex.Message);
            return null;
        }
    }

    private static string DescribeStep(AssistantStep step) => step.Tool switch
    {
        "search_songs" => Loc.F("Searching the songs for “{0}”", step.Detail),
        "get_song" => Loc.F("Checking song {0}", step.Detail),
        "get_bible_passage" => Loc.F("Looking up {0}", step.Detail),
        "list_bibles" => Loc.T("Listing the Bibles"),
        "list_themes" => Loc.T("Listing the themes"),
        "create_schedule" => Loc.F("Making the schedule (items: {0})", step.Detail),
        _ => step.Tool,
    };
}
