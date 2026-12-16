using System.ComponentModel;
using System.Text.Json;
using Cantibeam.Ai;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Settings;
using Microsoft.Extensions.AI;
using ModelContextProtocol;

namespace Cantibeam.Mcp;

/// <summary>What the assistant is doing, for a progress list: a tool name and its main argument.</summary>
public sealed record AssistantStep(string Tool, string Detail);

/// <summary>The result of <see cref="ScheduleAssistant.BuildAsync"/>: the schedule (null when none was made) and the AI's report.</summary>
public sealed record AssistantResult(Schedule? Schedule, string Report);

/// <summary>
/// Builds a schedule from an order of service with the AI service chosen in the options, inside Cantibeam.
/// It uses the same lookups as the MCP server, but cannot add songs, write files or add files from this
/// computer (an order of service from someone else must not pick files to embed): the schedule comes back
/// to the program unsaved, for the user to check.
/// </summary>
public static class ScheduleAssistant
{
    public const string Instructions =
        """
        You build a schedule (the order of a church service) in Cantibeam, church presentation software, from an order of service the user gives you.
        1. For each song in the order of service: search_songs by its title (or a line of its lyrics); when unsure whether a result is the song meant, check it with get_song. Songs are often listed with a song book and number ('Opwekking 733', 'Psalm 42: 1, 3'): search by book and number first ('opwekking 733'), then by title. When it names verses ('Psalm 42: 1 en 3'), give them as verses ('1, 3').
        2. For each Bible reading: check the reference with get_bible_passage. list_bibles shows the translations; leave the Bible empty to use the default.
        3. Call create_schedule once with all items in the order of the service. Use text items for parts the congregation should see on screen, such as the welcome, a prayer, the creed or announcements, but only when the order of service gives their text. Leave out parts that need nothing on screen.
        Only song, bible, text, countdown and overview items can be added: no pictures, videos, audio or presentations, even when the order of service names a file.
        If create_schedule reports problems, fix the items and call it again.
        Do not add songs that are not in the library, and do not guess: leave such items out.
        Finally, reply with a short report for the user in {language}: which items you added, and which parts of the order of service you left out or could not find, and why. Plain text, no Markdown.
        """;

    public static async Task<AssistantResult> BuildAsync(AiConfig config, CantibeamLibrary library, string orderOfService, string language, IProgress<AssistantStep>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(library);
        if (string.IsNullOrWhiteSpace(orderOfService))
        {
            throw new AiException("The order of service is empty.");
        }

        var tools = new CantibeamTools(library);
        Schedule? schedule = null;

        [Description("Creates the schedule with the items in order. Only song, bible, text, countdown and overview items can be added here. Every item is checked first; if any item is wrong, nothing is made and all problems are listed.")]
        async Task<string> CreateSchedule(
            [Description("The items in the order of the service.")] IReadOnlyList<ScheduleItemSpec> items,
            CancellationToken token)
        {
            var themes = await library.GetThemesAsync(token);
            var (built, errors) = await ScheduleBuilder.BuildAsync(items ?? [], library.Songs, library.GetBiblesAsync, themes, library.Settings, allowFiles: false, token);
            if (errors.Count > 0)
            {
                throw new McpException("Nothing was made. Fix these items:\n" + string.Join("\n", errors));
            }

            schedule = built;
            return $"The schedule was made with {built.Items.Count} items. Now write the report.";
        }

        AIFunction[] functions =
        [
            AIFunctionFactory.Create(tools.SearchSongs, "search_songs"),
            AIFunctionFactory.Create(tools.GetSong, "get_song"),
            AIFunctionFactory.Create(tools.ListBibles, "list_bibles"),
            AIFunctionFactory.Create(tools.GetBiblePassage, "get_bible_passage"),
            AIFunctionFactory.Create(tools.ListThemes, "list_themes"),
            AIFunctionFactory.Create(CreateSchedule, "create_schedule"),
        ];

        var aiTools = functions.Select(f => ToAiTool(f, progress)).ToList();
        var report = await AiClient.RunWithToolsAsync(
            config,
            Instructions.Replace("{language}", language, StringComparison.Ordinal),
            "Build the schedule for this order of service:\n\n" + orderOfService,
            aiTools,
            cancellationToken).ConfigureAwait(false);
        return new AssistantResult(schedule, report.Trim());
    }

    private static AiTool ToAiTool(AIFunction function, IProgress<AssistantStep>? progress) =>
        new(function.Name, function.Description, function.JsonSchema, async (input, cancellationToken) =>
        {
            var arguments = new AIFunctionArguments();
            if (input.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in input.EnumerateObject())
                {
                    arguments[property.Name] = property.Value.Clone();
                }
            }

            progress?.Report(new AssistantStep(function.Name, StepDetail(function.Name, input)));
            try
            {
                var result = await function.InvokeAsync(arguments, cancellationToken).ConfigureAwait(false);
                return result switch
                {
                    null => "OK",
                    string text => text,
                    JsonElement element => element.GetRawText(),
                    _ => JsonSerializer.Serialize(result, AIJsonUtilities.DefaultOptions),
                };
            }
            catch (Exception ex) when (ex is McpException or ArgumentException or JsonException or InvalidOperationException)
            {
                throw new AiToolException(ex.Message, ex);
            }
        });

    private static string StepDetail(string tool, JsonElement input)
    {
        static string Get(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : v.GetRawText() : string.Empty;

        return tool switch
        {
            "search_songs" => Get(input, "query"),
            "get_song" => Get(input, "id"),
            "get_bible_passage" => Get(input, "reference"),
            "create_schedule" => input.ValueKind == JsonValueKind.Object && input.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array
                ? items.GetArrayLength().ToString(System.Globalization.CultureInfo.InvariantCulture)
                : string.Empty,
            _ => string.Empty,
        };
    }
}
