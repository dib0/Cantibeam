using Cantibeam.Core.Settings;
using Cantibeam.Core.Translation;

namespace Cantibeam.Tests;

public sealed class LyricsTranslatorTests
{
    [Fact]
    public void Prompt_fills_in_language_title_and_author()
    {
        var prompt = LyricsTranslator.BuildPrompt("Into {language}: {title} by {author}.", " Nederlands ", "Amazing Grace", "John Newton");
        Assert.Equal("Into Nederlands: Amazing Grace by John Newton.", prompt);
    }

    [Fact]
    public void Empty_prompt_uses_the_default_and_a_missing_author_reads_naturally()
    {
        var prompt = LyricsTranslator.BuildPrompt("  ", "Deutsch", "Amazing Grace", "");
        Assert.Contains("into Deutsch", prompt, StringComparison.Ordinal);
        Assert.Contains("\"Amazing Grace\" by an unknown author", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("{", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void Lyrics_are_sent_with_section_titles_and_without_chords()
    {
        const string lyrics = "Verse 1\nG       C\nAmazing grace\nD\nhow sweet the sound\n\nChorus\nMy chains are gone\n";
        Assert.Equal("Verse 1\nAmazing grace\nhow sweet the sound\n\nChorus\nMy chains are gone", LyricsTranslator.PrepareLyrics(lyrics));
    }

    [Theory]
    [InlineData("```\nVers 1\nGenade\n```", "Vers 1\nGenade")]
    [InlineData("```text\r\nGenade\r\n```\r\n", "Genade")]
    [InlineData("  Genade\n\nRefrein  ", "Genade\n\nRefrein")]
    public void Reply_is_trimmed_and_unfenced(string reply, string expected) =>
        Assert.Equal(expected, LyricsTranslator.CleanReply(reply));

    [Fact]
    public void Api_key_round_trips_and_is_not_stored_in_plain_text()
    {
        const string key = "sk-test-1234567890";
        var stored = ApiKeyProtector.Protect(key);
        Assert.DoesNotContain(key, stored, StringComparison.Ordinal);
        Assert.Equal(key, ApiKeyProtector.Unprotect(stored));
        Assert.Null(ApiKeyProtector.Unprotect("dpapi:not-base64!"));
        Assert.Null(ApiKeyProtector.Unprotect(null));
    }

    [Fact]
    public void Translation_is_set_up_only_with_what_the_provider_needs()
    {
        var settings = new AppSettings();
        Assert.Null(settings.ToTranslationConfig());

        settings.TranslationProvider = TranslationProvider.Claude;
        Assert.Null(settings.ToTranslationConfig());

        settings.TranslationApiKeys["Claude"] = ApiKeyProtector.Protect("sk-ant-test");
        var config = settings.ToTranslationConfig();
        Assert.NotNull(config);
        Assert.Equal("sk-ant-test", config.ApiKey);
        Assert.Equal(LyricsTranslator.DefaultPrompt, config.Prompt);

        // A local server needs an address and a model, but no key.
        settings.TranslationProvider = TranslationProvider.Custom;
        Assert.Null(settings.ToTranslationConfig());
        settings.TranslationBaseUrl = "http://localhost:11434/v1";
        settings.TranslationModel = "llama3.1";
        Assert.NotNull(settings.ToTranslationConfig());
    }

    [Fact]
    public async Task Openai_compatible_server_gets_the_prompt_and_lyrics_and_the_reply_is_returned()
    {
        var port = FreePort();
        using var listener = new System.Net.HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/v1/");
        listener.Start();
        string? body = null;
        string? auth = null;
        var server = Task.Run(async () =>
        {
            var context = await listener.GetContextAsync();
            using (var reader = new StreamReader(context.Request.InputStream))
            {
                body = await reader.ReadToEndAsync();
            }

            auth = context.Request.Headers["Authorization"];
            var reply = """{"choices":[{"finish_reason":"stop","message":{"role":"assistant","content":"```\nVerse 1\nWonderbare genade\n```"}}]}"""u8.ToArray();
            context.Response.ContentType = "application/json";
            await context.Response.OutputStream.WriteAsync(reply);
            context.Response.Close();
        });

        var config = new TranslationConfig(TranslationProvider.Custom, "local-key", "llama3.1", new Uri($"http://127.0.0.1:{port}/v1"), "Into {language}.");
        var result = await LyricsTranslator.TranslateAsync(config, "Verse 1\nG\nAmazing grace", "Nederlands", "Amazing Grace", "", TestContext.Current.CancellationToken);
        await server;

        Assert.Equal("Verse 1\nWonderbare genade", result);
        Assert.Equal("Bearer local-key", auth);
        using var json = System.Text.Json.JsonDocument.Parse(body!);
        Assert.Equal("llama3.1", json.RootElement.GetProperty("model").GetString());
        var messages = json.RootElement.GetProperty("messages");
        Assert.Equal("Into Nederlands.", messages[0].GetProperty("content").GetString());
        Assert.Equal("Verse 1\nAmazing grace", messages[1].GetProperty("content").GetString());
    }

    private static int FreePort()
    {
        using var socket = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        socket.Start();
        return ((System.Net.IPEndPoint)socket.LocalEndpoint).Port;
    }

    [Fact]
    public async Task Empty_lyrics_are_refused_before_anything_is_sent()
    {
        var config = new TranslationConfig(TranslationProvider.OpenAI, "key", "", null, LyricsTranslator.DefaultPrompt);
        await Assert.ThrowsAsync<LyricsTranslationException>(() =>
            LyricsTranslator.TranslateAsync(config, "  \n ", "Nederlands", "Title", "Author", TestContext.Current.CancellationToken));
    }
}
