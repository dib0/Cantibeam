namespace Cantibeam.Core.Settings;

/// <summary>The AI services Cantibeam can use (translating, detecting sections, reading songs, building schedules). Stored by name in settings.json.</summary>
public enum AiProvider
{
    None,
    Claude,
    OpenAI,
    Gemini,
    DeepSeek,
    Mistral,
    OpenRouter,

    /// <summary>Any server with an OpenAI-compatible chat completions endpoint, such as Ollama or LM Studio.</summary>
    Custom,
}

/// <summary>Fixed facts about each <see cref="AiProvider"/>.</summary>
public static class AiProviders
{
    /// <summary>The model used when none is set. The user can name any other model the service offers.</summary>
    public static string DefaultModel(AiProvider provider) => provider switch
    {
        AiProvider.Claude => "claude-opus-5-5",
        AiProvider.OpenAI => "gpt-5",
        AiProvider.Gemini => "gemini-2.5-flash",
        AiProvider.DeepSeek => "deepseek-chat",
        AiProvider.Mistral => "mistral-large-latest",
        AiProvider.OpenRouter => "openrouter/auto",
        _ => string.Empty,
    };

    /// <summary>Base address of the OpenAI-compatible endpoint; null for Claude (own SDK) and Custom (set by the user).</summary>
    public static Uri? OpenAiCompatibleBase(AiProvider provider) => provider switch
    {
        AiProvider.OpenAI => new Uri("https://api.openai.com/v1/"),
        AiProvider.Gemini => new Uri("https://generativelanguage.googleapis.com/v1beta/openai/"),
        AiProvider.DeepSeek => new Uri("https://api.deepseek.com/"),
        AiProvider.Mistral => new Uri("https://api.mistral.ai/v1/"),
        AiProvider.OpenRouter => new Uri("https://openrouter.ai/api/v1/"),
        _ => null,
    };

    /// <summary>Where to get an API key; null when the service has no single place for it.</summary>
    public static string? KeyPage(AiProvider provider) => provider switch
    {
        AiProvider.Claude => "https://console.anthropic.com/settings/keys",
        AiProvider.OpenAI => "https://platform.openai.com/api-keys",
        AiProvider.Gemini => "https://aistudio.google.com/apikey",
        AiProvider.DeepSeek => "https://platform.deepseek.com/api_keys",
        AiProvider.Mistral => "https://console.mistral.ai/api-keys",
        AiProvider.OpenRouter => "https://openrouter.ai/keys",
        _ => null,
    };

    /// <summary>A local server (Custom) often needs no key; every hosted service does.</summary>
    public static bool NeedsKey(AiProvider provider) => provider is not (AiProvider.None or AiProvider.Custom);
}

/// <summary>How to reach the AI service chosen in the options.</summary>
public sealed record AiConfig(AiProvider Provider, string? ApiKey, string Model, Uri? BaseUrl)
{
    /// <summary>The model to ask: the one set in the options, or the provider's default.</summary>
    public string EffectiveModel => string.IsNullOrWhiteSpace(Model) ? AiProviders.DefaultModel(Provider) : Model.Trim();

    /// <summary>
    /// An optional lighter (faster, cheaper) model for the small tasks that are asked often or read a lot: finding
    /// Bible references while listening, dividing lyrics into sections and choosing songs for a theme. Null or
    /// empty uses <see cref="Model"/> for those too.
    /// </summary>
    public string? LightModel { get; init; }

    /// <summary>This service with the lighter model, when one is set; otherwise this service as it is.</summary>
    public AiConfig Light() => string.IsNullOrWhiteSpace(LightModel) ? this : this with { Model = LightModel.Trim() };

    /// <summary>
    /// Which network addresses the OpenAI-compatible calls may connect to, checked when each connection opens
    /// (after the name is looked up, so redirects and changing names cannot get around it). Null allows every
    /// address, as in the desktop app; the portal allows only public addresses, so a server address typed into its
    /// settings cannot reach the portal's own network.
    /// </summary>
    public Func<System.Net.IPAddress, bool>? AllowAddress { get; init; }
}
