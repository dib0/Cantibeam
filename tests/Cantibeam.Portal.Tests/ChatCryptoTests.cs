using System.Text.Json;
using Cantibeam.Sync.Client;
using Cantibeam.Sync.Contracts;

namespace Cantibeam.Portal.Tests;

/// <summary>
/// The mobile app's chat encryption must read what the browser's encrypted and the other way round.
/// <c>tests/remote-pages/chat-vectors.json</c> holds one set made by each; the browser code is checked against the
/// same file by <c>chat-crypto.test.js</c>.
/// </summary>
public sealed class ChatCryptoTests
{
    public static TheoryData<string> Makers => ["dotnet", "browser"];

    [Theory]
    [MemberData(nameof(Makers))]
    public void The_app_reads_what_either_side_encrypted(string maker)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Cantibeam.slnx")))
        {
            dir = dir.Parent;
        }

        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir!.FullName, "tests", "remote-pages", "chat-vectors.json")));
        var v = json.RootElement.GetProperty(maker);
        string S(string name) => v.GetProperty(name).GetString()!;
        var i = v.GetProperty("identity");
        var identity = new ChatIdentityDto(i.GetProperty("publicKey").GetString()!, i.GetProperty("wrappedPrivateKey").GetString()!, i.GetProperty("salt").GetString()!, i.GetProperty("iterations").GetInt32());
        var conversation = Guid.Parse(S("conversationId"));
        var version = v.GetProperty("version").GetInt32();

        var privateKey = ChatCrypto.Unlock(identity, S("password"))!;
        Assert.Equal(S("privateKey"), Convert.ToBase64String(privateKey));
        Assert.Equal(S("securityCode"), ChatCrypto.SecurityCode(identity.PublicKey));

        var key = ChatCrypto.UnwrapKey(S("envelope"), privateKey, conversation, version)!;
        Assert.Equal(S("conversationKey"), Convert.ToBase64String(key));

        var message = new ChatMessageDto(Guid.NewGuid(), 1, "text", Guid.Parse(S("senderId")), "Someone", DateTimeOffset.UnixEpoch, version, S("body"));
        var content = ChatCrypto.Decrypt(key, conversation, message)!;
        Assert.Equal(S("text"), content.Text);
        Assert.Equal("grace.txt", content.File!.Name);
        Assert.Equal("text/plain", content.File.Type);
        Assert.Equal(S("filePlain"), Convert.ToBase64String(ChatCrypto.DecryptFile(Convert.FromBase64String(S("fileCipher")), content.File.Key, content.File.Iv)!));
    }
}
