using System.Net.Http.Headers;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.Text;

using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;
using Anthropic;
using Cantibeam.Core.Settings;
using Cantibeam.Core;

namespace Cantibeam.Ai;

/// <summary>A picture sent with a request, such as a photo of a songbook page.</summary>
public sealed record AiImage(byte[] Data, string MediaType);

/// <summary>
/// A function the AI may call while working, such as searching the song library. <see cref="Invoke"/> gets the
/// arguments as JSON and returns the result as text; it throws <see cref="AiToolException"/> to tell the AI
/// what was wrong with a call.
/// </summary>
public sealed record AiTool(string Name, string Description, JsonElement Schema, Func<JsonElement, CancellationToken, Task<string>> Invoke);

/// <summary>A tool call failed in a way the AI can correct; the message goes back to the AI.</summary>
public sealed class AiToolException : Exception
{
    public AiToolException() { }

    public AiToolException(string message) : base(message) { }

    public AiToolException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>A request to the AI service failed; <see cref="Exception.Message"/> is written for the user.</summary>
public sealed class AiException : Exception
{
    public AiException() { }

    public AiException(string message) : base(message) { }

    public AiException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>
/// Talks to the AI service chosen in the options. Claude goes through the official Anthropic SDK; every other
/// service is called on its OpenAI-compatible chat completions endpoint.
/// </summary>
public static class AiClient
{
    /// <summary>Most rounds of tool calls in one task, so a confused model cannot run up the bill.</summary>
    public const int MaxToolRounds = 40;

    private const int MaxTokens = 16000;

    // Claude models that accept the server-side refusal fallback.
    private static readonly HashSet<string> FallbackModels = new(StringComparer.Ordinal)
    {
        "claude-fable-5-2", "claude-fable-5-1", "claude-opus-5-5", "claude-opus-5", "claude-sonnet-5-5",
    };

    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        ConnectCallback = ConnectAsync,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    })
    {
        Timeout = TimeSpan.FromMinutes(5),
    };

    // The address filter of a request (AiConfig.AllowAddress), read when its connection is opened.
    private static readonly HttpRequestOptionsKey<Func<IPAddress, bool>?> AllowAddressKey = new("Cantibeam.AllowAddress");

    // Opens the connection for the OpenAI-compatible calls, only to addresses AllowAddress accepts.
    internal static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.InitialRequestMessage.Options.TryGetValue(AllowAddressKey, out var filter);
        var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellationToken).ConfigureAwait(false);
        var allowed = filter is null ? addresses : Array.FindAll(addresses, a => filter(a));
        if (allowed.Length == 0)
        {
            throw new HttpRequestException(CoreText.T("This server does not allow the AI service's address."));
        }

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(allowed, context.DnsEndPoint.Port, cancellationToken).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>Sends instructions and a message (with optional pictures) and returns the reply text.</summary>
    public static Task<string> CompleteAsync(AiConfig config, string instructions, string message, IReadOnlyList<AiImage>? images = null, CancellationToken cancellationToken = default) =>
        RunAsync(config, instructions, message, images ?? [], [], cancellationToken);

    /// <summary>
    /// Sends instructions and a message, lets the AI call <paramref name="tools"/> as often as it needs (up to
    /// <see cref="MaxToolRounds"/> rounds) and returns its final reply text.
    /// </summary>
    public static Task<string> RunWithToolsAsync(AiConfig config, string instructions, string message, IReadOnlyList<AiTool> tools, CancellationToken cancellationToken = default) =>
        RunAsync(config, instructions, message, [], tools, cancellationToken);

    private static Task<string> RunAsync(AiConfig config, string instructions, string message, IReadOnlyList<AiImage> images, IReadOnlyList<AiTool> tools, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        return config.Provider switch
        {
            AiProvider.None => throw new AiException(CoreText.T("No AI service is set in the options.")),
            AiProvider.Claude => ClaudeAsync(config, instructions, message, images, tools, cancellationToken),
            _ => OpenAiCompatibleAsync(config, instructions, message, images, tools, cancellationToken),
        };
    }

    // ---- Claude ----

    private static async Task<string> ClaudeAsync(AiConfig config, string instructions, string message, IReadOnlyList<AiImage> images, IReadOnlyList<AiTool> tools, CancellationToken cancellationToken)
    {
        // A base address is only set for Claude by tests, which use a stand-in server.
        var client = config.BaseUrl is { } baseUrl
            ? new AnthropicClient { ApiKey = config.ApiKey, BaseUrl = baseUrl.ToString().TrimEnd('/') }
            : new AnthropicClient { ApiKey = config.ApiKey };
        var model = config.EffectiveModel;
        var useFallback = FallbackModels.Contains(model);

        List<BetaContentBlockParam> firstContent = [];
        foreach (var image in images)
        {
            firstContent.Add(new BetaImageBlockParam { Source = new BetaBase64ImageSource { Data = Convert.ToBase64String(image.Data), MediaType = image.MediaType } });
        }

        firstContent.Add(new BetaTextBlockParam { Text = message });
        List<BetaMessageParam> messages = [new BetaUserMessageParam { Content = firstContent }];
        List<BetaToolUnion>? toolDefinitions = tools.Count == 0 ? null : [.. tools.Select(ToClaudeTool)];

        for (var round = 0; round <= MaxToolRounds; round++)
        {
            var parameters = new MessageCreateParams
            {
                Model = model,
                MaxTokens = MaxTokens,
                System = instructions,
                Messages = messages,
                Tools = toolDefinitions,
            };

            // Only set when used: an explicit null would be sent as "fallbacks": null.
            if (useFallback)
            {
                parameters = parameters with { Betas = ["server-side-fallback-2026-07-01"], Fallbacks = new Default() };
            }

            var response = await SendClaudeAsync(client, parameters, cancellationToken).ConfigureAwait(false);
            if (response.StopReason == "refusal")
            {
                throw new AiException(CoreText.T("The AI service declined this request."));
            }

            var toolUses = response.Content.Select(b => b.TryPickToolUse(out var use) ? use : null).OfType<BetaToolUseBlock>().ToList();
            if (response.StopReason == "pause_turn")
            {
                messages.Add(new BetaAssistantMessageParam { Content = response.Content.Select(b => new BetaContentBlockParam(b.Json)).ToList() });
                continue;
            }

            if (response.StopReason != "tool_use" || toolUses.Count == 0)
            {
                if (response.StopReason == "max_tokens")
                {
                    throw new AiException(CoreText.T("The AI service's answer was too long and was cut off."));
                }

                return string.Concat(response.Content.Select(b => b.TryPickText(out var t) ? t.Text : string.Empty));
            }

            // Send the turn back unchanged (thinking blocks included), then one result per tool call.
            messages.Add(new BetaAssistantMessageParam { Content = response.Content.Select(b => new BetaContentBlockParam(b.Json)).ToList() });
            List<BetaContentBlockParam> results = [];
            foreach (var use in toolUses)
            {
                var input = ToElement(use.Input);
                var (text, isError) = await InvokeToolAsync(tools, use.Name, input, cancellationToken).ConfigureAwait(false);
                results.Add(new BetaToolResultBlockParam { ToolUseID = use.ID, Content = text, IsError = isError });
            }

            messages.Add(new BetaUserMessageParam { Content = results });
        }

        throw new AiException(CoreText.T("The AI service needed too many steps and was stopped."));
    }

    private static BetaToolUnion ToClaudeTool(AiTool tool)
    {
        var schema = tool.Schema.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());
        return new BetaTool
        {
            Name = tool.Name,
            Description = tool.Description,
            InputSchema = InputSchema.FromRawUnchecked(schema),
        };
    }

    private static async Task<BetaMessage> SendClaudeAsync(AnthropicClient client, MessageCreateParams parameters, CancellationToken cancellationToken)
    {
        try
        {
            return await client.Beta.Messages.Create(parameters, cancellationToken).ConfigureAwait(false);
        }
        catch (AnthropicUnauthorizedException ex)
        {
            throw new AiException(KeyNotAccepted, ex);
        }
        catch (AnthropicRateLimitException ex)
        {
            throw new AiException(Busy, ex);
        }
        catch (AnthropicApiException ex)
        {
            throw new AiException(CoreText.F("The AI service reported an error: {0}", ex.Message), ex);
        }
        catch (HttpRequestException ex)
        {
            throw new AiException(CoreText.F("The AI service could not be reached: {0}", ex.Message), ex);
        }
    }

    // ---- OpenAI-compatible services ----

    private static async Task<string> OpenAiCompatibleAsync(AiConfig config, string instructions, string message, IReadOnlyList<AiImage> images, IReadOnlyList<AiTool> tools, CancellationToken cancellationToken)
    {
        var baseUrl = config.Provider == AiProvider.Custom ? config.BaseUrl : AiProviders.OpenAiCompatibleBase(config.Provider);
        if (baseUrl is null)
        {
            throw new AiException(CoreText.T("Set the server address of the AI service in the options."));
        }

        if (!baseUrl.AbsoluteUri.EndsWith('/'))
        {
            baseUrl = new Uri(baseUrl.AbsoluteUri + "/");
        }

        JsonNode userContent = message;
        if (images.Count > 0)
        {
            var parts = new JsonArray();
            foreach (var image in images)
            {
                parts.Add((JsonNode)new JsonObject
                {
                    ["type"] = "image_url",
                    ["image_url"] = new JsonObject { ["url"] = $"data:{image.MediaType};base64,{Convert.ToBase64String(image.Data)}" },
                });
            }

            parts.Add((JsonNode)new JsonObject { ["type"] = "text", ["text"] = message });
            userContent = parts;
        }

        var messages = new JsonArray(
            new JsonObject { ["role"] = "system", ["content"] = instructions },
            new JsonObject { ["role"] = "user", ["content"] = userContent });

        JsonArray? toolDefinitions = null;
        if (tools.Count > 0)
        {
            toolDefinitions = [];
            foreach (var tool in tools)
            {
                toolDefinitions.Add((JsonNode)new JsonObject
                {
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = tool.Name,
                        ["description"] = tool.Description,
                        ["parameters"] = JsonNode.Parse(tool.Schema.GetRawText()),
                    },
                });
            }
        }

        for (var round = 0; round <= MaxToolRounds; round++)
        {
            var body = new JsonObject { ["model"] = config.EffectiveModel, ["messages"] = messages.DeepClone() };
            if (toolDefinitions is not null)
            {
                body["tools"] = toolDefinitions.DeepClone();
            }

            var reply = await PostAsync(baseUrl, config.ApiKey, config.AllowAddress, body, cancellationToken).ConfigureAwait(false);
            var choice = reply["choices"] is JsonArray { Count: > 0 } choices ? choices[0] : null;
            var finish = choice?["finish_reason"]?.GetValue<string>();
            if (finish == "content_filter")
            {
                throw new AiException(CoreText.T("The AI service declined this request."));
            }

            var answer = choice?["message"] as JsonObject ?? throw new AiException(CoreText.F("The AI service reported an error: {0}", "no message"));
            var calls = answer["tool_calls"] as JsonArray;
            if (calls is null || calls.Count == 0)
            {
                if (finish == "length")
                {
                    throw new AiException(CoreText.T("The AI service's answer was too long and was cut off."));
                }

                return ContentText(answer["content"]);
            }

            messages.Add(answer.DeepClone());
            foreach (var call in calls)
            {
                var id = call?["id"]?.GetValue<string>() ?? string.Empty;
                var name = call?["function"]?["name"]?.GetValue<string>() ?? string.Empty;
                var arguments = call?["function"]?["arguments"];
                string text;
                try
                {
                    // Arguments come as a JSON string; a few servers send the object itself.
                    using var input = JsonDocument.Parse(arguments is JsonValue v && v.TryGetValue<string>(out var raw) ? (string.IsNullOrWhiteSpace(raw) ? "{}" : raw) : arguments?.ToJsonString() ?? "{}");
                    (text, var isError) = await InvokeToolAsync(tools, name, input.RootElement, cancellationToken).ConfigureAwait(false);
                    if (isError)
                    {
                        text = "Error: " + text;
                    }
                }
                catch (JsonException)
                {
                    text = "Error: the arguments were not valid JSON.";
                }

                messages.Add((JsonNode)new JsonObject { ["role"] = "tool", ["tool_call_id"] = id, ["content"] = text });
            }
        }

        throw new AiException(CoreText.T("The AI service needed too many steps and was stopped."));
    }

    // Content is usually a string; some servers send a list of text parts.
    private static string ContentText(JsonNode? content) => content switch
    {
        JsonValue value when value.TryGetValue<string>(out var text) => text,
        JsonArray parts => string.Concat(parts.Select(p => p?["text"]?.GetValue<string>() ?? string.Empty)),
        _ => string.Empty,
    };

    // Built by hand rather than with JsonSerializer, which is not safe when the app is trimmed.
    private static JsonElement ToElement(IReadOnlyDictionary<string, JsonElement> input)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (var (name, value) in input)
            {
                writer.WritePropertyName(name);
                value.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        using var document = JsonDocument.Parse(buffer.ToArray());
        return document.RootElement.Clone();
    }

    private static Task<JsonNode> PostAsync(Uri baseUrl, string? apiKey, Func<IPAddress, bool>? allowAddress, JsonObject body, CancellationToken cancellationToken) =>
        SendAsync(new Uri(baseUrl, "chat/completions"), new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), apiKey, allowAddress, cancellationToken);

    /// <summary>The speech recognition model used when none is set, for the services that offer one.</summary>
    public static string DefaultTranscriptionModel(AiProvider provider) => provider switch
    {
        AiProvider.OpenAI => "gpt-4o-mini-transcribe",
        AiProvider.Mistral => "voxtral-mini-latest",
        _ => "whisper-1",
    };

    /// <summary>Whether the service can turn speech into text: OpenAI, Mistral, or an OpenAI-compatible server.</summary>
    public static bool CanTranscribe(AiProvider provider) => provider is AiProvider.OpenAI or AiProvider.Mistral or AiProvider.Custom;

    /// <summary>
    /// The words spoken in a WAV recording, from the service's OpenAI-compatible audio/transcriptions endpoint.
    /// <paramref name="language"/> is a two-letter code that helps recognition; null lets the service detect it.
    /// </summary>
    public static async Task<string> TranscribeAsync(AiConfig config, byte[] wav, string? language, string? model, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(wav);
        var baseUrl = config.Provider == AiProvider.Custom ? config.BaseUrl : AiProviders.OpenAiCompatibleBase(config.Provider);
        if (!CanTranscribe(config.Provider) || baseUrl is null)
        {
            throw new AiException(CoreText.T("Live captions need OpenAI, Mistral or an OpenAI-compatible server with speech recognition. Choose one in Options, AI."));
        }

        using var form = new MultipartFormDataContent();
        var audio = new ByteArrayContent(wav);
        audio.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(audio, "file", "speech.wav");
        form.Add(new StringContent(string.IsNullOrWhiteSpace(model) ? DefaultTranscriptionModel(config.Provider) : model.Trim()), "model");
        form.Add(new StringContent("json"), "response_format");
        if (!string.IsNullOrWhiteSpace(language))
        {
            form.Add(new StringContent(language.Trim()), "language");
        }

        var root = await SendAsync(new Uri(baseUrl, "audio/transcriptions"), form, config.ApiKey, config.AllowAddress, cancellationToken).ConfigureAwait(false);
        return root["text"]?.ToString().Trim() ?? string.Empty;
    }

    private static async Task<JsonNode> SendAsync(Uri url, HttpContent content, string? apiKey, Func<IPAddress, bool>? allowAddress, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
        if (!string.IsNullOrEmpty(apiKey))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }

        // Pooled connections are shared per host and port; the portal gives every request the same filter.
        request.Options.Set(AllowAddressKey, allowAddress);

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
            throw new AiException(CoreText.F("The AI service could not be reached: {0}", ex.Message), ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AiException(CoreText.F("The AI service could not be reached: {0}", ex.Message), ex);
        }

        switch (status)
        {
            case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden:
                throw new AiException(KeyNotAccepted);
            case HttpStatusCode.TooManyRequests:
                throw new AiException(Busy);
        }

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch (JsonException ex)
        {
            // A success code with something other than JSON is usually a wrong server address (a web page).
            throw new AiException(
                (int)status < 400
                    ? CoreText.T("The server did not answer like an AI service. Check the server address in Options, AI.")
                    : CoreText.F("The AI service reported an error: {0}", $"HTTP {(int)status}"),
                ex);
        }

        if ((int)status >= 400 || root is null)
        {
            var detail = root?["error"] is JsonObject error ? error["message"]?.ToString() : root?["error"]?.ToString();
            throw new AiException(CoreText.F("The AI service reported an error: {0}", string.IsNullOrWhiteSpace(detail) ? $"HTTP {(int)status}" : detail));
        }

        return root;
    }

    // ---- Shared ----

    private static async Task<(string Text, bool IsError)> InvokeToolAsync(IReadOnlyList<AiTool> tools, string name, JsonElement input, CancellationToken cancellationToken)
    {
        var tool = tools.FirstOrDefault(t => t.Name == name);
        if (tool is null)
        {
            return ($"There is no tool named '{name}'.", true);
        }

        try
        {
            return (await tool.Invoke(input, cancellationToken).ConfigureAwait(false), false);
        }
        catch (AiToolException ex)
        {
            return (ex.Message, true);
        }
    }

    private static string KeyNotAccepted => CoreText.T("The API key was not accepted. Check it in Options, AI.");

    private static string Busy => CoreText.T("The AI service is busy or the account's limit is reached. Try again later.");

    /// <summary>The first JSON object in a reply, which may be wrapped in a code fence or text.</summary>
    public static JsonElement ParseJsonObject(string reply)
    {
        var start = reply.IndexOf('{', StringComparison.Ordinal);
        var end = reply.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            throw new AiException(CoreText.T("The AI service's answer could not be read."));
        }

        try
        {
            using var document = JsonDocument.Parse(reply[start..(end + 1)]);
            return document.RootElement.Clone();
        }
        catch (JsonException ex)
        {
            throw new AiException(CoreText.T("The AI service's answer could not be read."), ex);
        }
    }

    /// <summary>A string property of a JSON object, or empty.</summary>
    public static string GetString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!.Trim()
            : string.Empty;
}
