using System.Text.Json;
using Cantibeam.Ai;

namespace Cantibeam.Tests;

public sealed class ScriptureDetectorTests
{
    [Fact]
    public void Only_short_distinct_strings_are_read_from_the_reply()
    {
        using var reply = JsonDocument.Parse("""{"references": ["John 3:16", " john 3:16 ", 12, "", null, "Psalm 23", "%LONG%"]}""".Replace("%LONG%", new string('x', 70), StringComparison.Ordinal));
        Assert.Equal(["John 3:16", "Psalm 23"], ScriptureDetector.Read(reply.RootElement));
        using var none = JsonDocument.Parse("""{"other": 1}""");
        Assert.Empty(ScriptureDetector.Read(none.RootElement));
        using var array = JsonDocument.Parse("[]");
        Assert.Empty(ScriptureDetector.Read(array.RootElement));
        Assert.Contains("English book name", ScriptureDetector.Instructions, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nothing_is_asked_for_an_empty_transcript()
    {
        Assert.Empty(await ScriptureDetector.DetectAsync(new Core.Settings.AiConfig(Core.Settings.AiProvider.Custom, "x", "m", new Uri("http://127.0.0.1:9/")), "  ", TestContext.Current.CancellationToken));
    }
}
