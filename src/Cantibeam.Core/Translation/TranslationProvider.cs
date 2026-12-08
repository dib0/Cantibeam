namespace Cantibeam.Core.Translation;

/// <summary>The AI services that can translate lyrics. Stored by name in settings.json.</summary>
public enum TranslationProvider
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

/// <summary>Fixed facts about each <see cref="TranslationProvider"/>.</summary>
public static class TranslationProviders
{
    /// <summary>The model used when none is set. The user can name any other model the service offers.</summary>
    public static string DefaultModel(TranslationProvider provider) => provider switch
    {
        TranslationProvider.Claude => "claude-opus-5-5",
        TranslationProvider.OpenAI => "gpt-5",
        TranslationProvider.Gemini => "gemini-2.5-flash",
        TranslationProvider.DeepSeek => "deepseek-chat",
        TranslationProvider.Mistral => "mistral-large-latest",
        TranslationProvider.OpenRouter => "openrouter/auto",
        _ => string.Empty,
    };

    /// <summary>Base address of the OpenAI-compatible endpoint; null for Claude (own SDK) and Custom (set by the user).</summary>
    public static Uri? OpenAiCompatibleBase(TranslationProvider provider) => provider switch
    {
        TranslationProvider.OpenAI => new Uri("https://api.openai.com/v1/"),
        TranslationProvider.Gemini => new Uri("https://generativelanguage.googleapis.com/v1beta/openai/"),
        TranslationProvider.DeepSeek => new Uri("https://api.deepseek.com/"),
        TranslationProvider.Mistral => new Uri("https://api.mistral.ai/v1/"),
        TranslationProvider.OpenRouter => new Uri("https://openrouter.ai/api/v1/"),
        _ => null,
    };

    /// <summary>Where to get an API key; null when the service has no single place for it.</summary>
    public static string? KeyPage(TranslationProvider provider) => provider switch
    {
        TranslationProvider.Claude => "https://console.anthropic.com/settings/keys",
        TranslationProvider.OpenAI => "https://platform.openai.com/api-keys",
        TranslationProvider.Gemini => "https://aistudio.google.com/apikey",
        TranslationProvider.DeepSeek => "https://platform.deepseek.com/api_keys",
        TranslationProvider.Mistral => "https://console.mistral.ai/api-keys",
        TranslationProvider.OpenRouter => "https://openrouter.ai/keys",
        _ => null,
    };

    /// <summary>A local server (Custom) often needs no key; every hosted service does.</summary>
    public static bool NeedsKey(TranslationProvider provider) => provider is not (TranslationProvider.None or TranslationProvider.Custom);
}
