using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;
using Cantibeam.Core.Lyrics;

namespace Cantibeam.Core.Translation;

/// <summary>What <see cref="LyricsTranslator"/> needs to reach a service; built from the settings.</summary>
public sealed record TranslationConfig(TranslationProvider Provider, string? ApiKey, string Model, Uri? BaseUrl, string Prompt);

/// <summary>A translation failed; <see cref="Exception.Message"/> is written for the user.</summary>
public sealed class LyricsTranslationException : Exception
{
    public LyricsTranslationException() { }

    public LyricsTranslationException(string message) : base(message) { }

    public LyricsTranslationException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>
/// Translates song lyrics with a large language model. Claude goes through the official Anthropic SDK;
/// every other service is called on its OpenAI-compatible chat completions endpoint.
/// </summary>
public static class LyricsTranslator
{
    /// <summary>
    /// The instructions sent with the lyrics. {language}, {title} and {author} are filled in. Section titles
    /// must come back unchanged: translations are matched to the song's sequence by them.
    /// </summary>
    public const string DefaultPrompt =
        """
        You translate worship song lyrics into {language}, for projection during a church service. The song is "{title}" by {author}.

        Translate faithfully and naturally, so that the words read well and can be sung; keep each line close in length to the original.
        The lyrics are divided into sections separated by blank lines. Keep exactly the same sections in the same order, each with the same number of lines, and separate them with blank lines.
        A section can start with a title line such as "Verse 1", "Chorus" or "Bridge". Copy those title lines exactly as they are; do not translate them.

        Reply with the translated lyrics only, without an introduction, notes, quotation marks or other formatting.
        """;

    // Claude models that accept the server-side refusal fallback.
    private static readonly HashSet<string> FallbackModels = new(StringComparer.Ordinal)
    {
        "claude-fable-5-2", "claude-fable-5-1", "claude-opus-5-5", "claude-opus-5", "claude-sonnet-5-5",
    };

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };

    /// <summary>The instructions with the placeholders filled in.</summary>
    public static string BuildPrompt(string template, string language, string title, string author) =>
        (string.IsNullOrWhiteSpace(template) ? DefaultPrompt : template)
            .Replace("{language}", language.Trim(), StringComparison.Ordinal)
            .Replace("{title}", title.Trim(), StringComparison.Ordinal)
            .Replace("{author}", string.IsNullOrWhiteSpace(author) ? "an unknown author" : author.Trim(), StringComparison.Ordinal);

    /// <summary>
    /// The lyrics as sent: sections with their titles, without chord lines (a translation has no chords,
    /// and chord names would only confuse the model).
    /// </summary>
    public static string PrepareLyrics(string lyrics)
    {
        var builder = new StringBuilder();
        foreach (var section in LyricsParser.Parse(lyrics))
        {
            if (builder.Length > 0)
            {
                builder.Append("\n\n");
            }

            var lines = section.Title.Length > 0 ? section.Lines.Prepend(section.Title) : section.Lines;
            builder.AppendJoin('\n', lines.Select(l => l.TrimEnd()));
        }

        return builder.ToString();
    }

    /// <summary>The reply as lyrics: trimmed, without a Markdown code fence some models wrap around it.</summary>
    public static string CleanReply(string reply)
    {
        var text = reply.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            var firstLineEnd = text.IndexOf('\n', StringComparison.Ordinal);
            text = firstLineEnd < 0 ? string.Empty : text[(firstLineEnd + 1)..];
            if (text.EndsWith("```", StringComparison.Ordinal))
            {
                text = text[..^3];
            }
        }

        return text.Trim();
    }

    public static async Task<string> TranslateAsync(TranslationConfig config, string lyrics, string language, string title, string author, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        var text = PrepareLyrics(lyrics);
        if (text.Length == 0)
        {
            throw new LyricsTranslationException(CoreText.T("The song has no lyrics to translate."));
        }

        var prompt = BuildPrompt(config.Prompt, language, title, author);
        var model = string.IsNullOrWhiteSpace(config.Model) ? TranslationProviders.DefaultModel(config.Provider) : config.Model.Trim();
        var reply = config.Provider switch
        {
            TranslationProvider.None => throw new LyricsTranslationException(CoreText.T("No translation service is set in the options.")),
            TranslationProvider.Claude => await ClaudeAsync(config, model, prompt, text, cancellationToken).ConfigureAwait(false),
            _ => await OpenAiCompatibleAsync(config, model, prompt, text, cancellationToken).ConfigureAwait(false),
        };

        var cleaned = CleanReply(reply);
        return cleaned.Length > 0 ? cleaned : throw new LyricsTranslationException(CoreText.T("The translation service sent back no text."));
    }

    private static async Task<string> ClaudeAsync(TranslationConfig config, string model, string prompt, string lyrics, CancellationToken cancellationToken)
    {
        var client = new AnthropicClient { ApiKey = config.ApiKey };
        var useFallback = FallbackModels.Contains(model);
        var parameters = new MessageCreateParams
        {
            Model = model,
            MaxTokens = 16000,
            System = prompt,
            Messages = [new BetaUserMessageParam { Content = lyrics }],
            Betas = useFallback ? ["server-side-fallback-2026-07-01"] : null,
            Fallbacks = useFallback ? new Default() : null,
        };

        BetaMessage response;
        try
        {
            response = await client.Beta.Messages.Create(parameters, cancellationToken).ConfigureAwait(false);
        }
        catch (AnthropicUnauthorizedException ex)
        {
            throw new LyricsTranslationException(CoreText.T("The API key was not accepted. Check it in Options, Translation."), ex);
        }
        catch (AnthropicRateLimitException ex)
        {
            throw new LyricsTranslationException(CoreText.T("The translation service is busy or the account's limit is reached. Try again later."), ex);
        }
        catch (AnthropicApiException ex)
        {
            throw new LyricsTranslationException(CoreText.F("The translation service reported an error: {0}", ex.Message), ex);
        }
        catch (HttpRequestException ex)
        {
            throw new LyricsTranslationException(CoreText.F("The translation service could not be reached: {0}", ex.Message), ex);
        }

        if (response.StopReason == "refusal")
        {
            throw new LyricsTranslationException(CoreText.T("The translation service declined to translate this song."));
        }

        return string.Concat(response.Content.Select(b => b.TryPickText(out var t) ? t.Text : string.Empty));
    }

    private static async Task<string> OpenAiCompatibleAsync(TranslationConfig config, string model, string prompt, string lyrics, CancellationToken cancellationToken)
    {
        var baseUrl = config.Provider == TranslationProvider.Custom ? config.BaseUrl : TranslationProviders.OpenAiCompatibleBase(config.Provider);
        if (baseUrl is null)
        {
            throw new LyricsTranslationException(CoreText.T("Set the server address for the translation service in the options."));
        }

        if (!baseUrl.AbsoluteUri.EndsWith('/'))
        {
            baseUrl = new Uri(baseUrl.AbsoluteUri + "/");
        }

        var body = new JsonObject
        {
            ["model"] = model,
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = prompt },
                new JsonObject { ["role"] = "user", ["content"] = lyrics },
            },
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUrl, "chat/completions"))
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrEmpty(config.ApiKey))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey);
        }

        string json;
        HttpStatusCode status;
        try
        {
            using var response = await Http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            status = response.StatusCode;
            json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new LyricsTranslationException(CoreText.F("The translation service could not be reached: {0}", ex.Message), ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new LyricsTranslationException(CoreText.F("The translation service could not be reached: {0}", ex.Message), ex);
        }

        switch (status)
        {
            case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden:
                throw new LyricsTranslationException(CoreText.T("The API key was not accepted. Check it in Options, Translation."));
            case HttpStatusCode.TooManyRequests:
                throw new LyricsTranslationException(CoreText.T("The translation service is busy or the account's limit is reached. Try again later."));
        }

        try
        {
            var root = JsonNode.Parse(json);
            if ((int)status >= 400)
            {
                var detail = root?["error"]?["message"]?.GetValue<string>() ?? $"HTTP {(int)status}";
                throw new LyricsTranslationException(CoreText.F("The translation service reported an error: {0}", detail));
            }

            var choice = root?["choices"]?[0];
            if (choice?["finish_reason"]?.GetValue<string>() == "content_filter")
            {
                throw new LyricsTranslationException(CoreText.T("The translation service declined to translate this song."));
            }

            return choice?["message"]?["content"]?.GetValue<string>() ?? string.Empty;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new LyricsTranslationException(CoreText.F("The translation service reported an error: {0}", $"HTTP {(int)status}"), ex);
        }
    }
}
