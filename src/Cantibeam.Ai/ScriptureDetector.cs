using System.Text.Json;
using Cantibeam.Core.Settings;

namespace Cantibeam.Ai;

/// <summary>
/// Finds the Bible passages a preacher refers to in a piece of a sermon transcript, also when they are spoken in
/// words ("John chapter three, verse sixteen"). Only references are asked for; the Bible text itself always comes
/// from the Bibles in Cantibeam.
/// </summary>
public static class ScriptureDetector
{
    public const string Instructions =
        """
        You read a live transcript of a sermon or talk, in any language, made by speech recognition, so it may have errors.
        Find the Bible passages the speaker refers to, also when spoken in words, such as "John chapter three verse sixteen" or "het derde hoofdstuk van Johannes, vers zestien".
        Give each as a reference with the English book name: "John 3:16", "John 3:16-18", "Psalm 23", "1 Corinthians 13:4-7".
        Only passages that the speaker clearly names with a book and a chapter. Never guess a passage from a quotation or a theme.
        Reply with JSON only, in this form: {"references": ["John 3:16"]}. With no references: {"references": []}.
        """;

    /// <summary>The references in a piece of transcript; none when it is empty.</summary>
    public static async Task<IReadOnlyList<string>> DetectAsync(AiConfig config, string transcript, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(transcript))
        {
            return [];
        }

        var reply = await AiClient.CompleteAsync(config.Light(), Instructions, transcript.Trim(), cancellationToken: cancellationToken).ConfigureAwait(false);
        return Read(AiClient.ParseJsonObject(reply));
    }

    /// <summary>The references in a reply; anything that is not a short string is left out.</summary>
    public static IReadOnlyList<string> Read(JsonElement reply)
    {
        var result = new List<string>();
        if (reply.ValueKind == JsonValueKind.Object && reply.TryGetProperty("references", out var references) && references.ValueKind == JsonValueKind.Array)
        {
            foreach (var reference in references.EnumerateArray())
            {
                if (reference.ValueKind == JsonValueKind.String && reference.GetString()!.Trim() is { Length: > 0 and <= 60 } text
                    && !result.Contains(text, StringComparer.OrdinalIgnoreCase))
                {
                    result.Add(text);
                }
            }
        }

        return result;
    }
}
