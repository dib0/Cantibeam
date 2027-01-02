using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cantibeam.Sync.Contracts;

namespace Cantibeam.Sync.Client;

/// <summary>What a member wrote: text, and optionally a shared file.</summary>
public sealed record ChatContent(
    [property: JsonPropertyName("t")] string Text,
    [property: JsonPropertyName("f")] ChatAttachment? File = null);

/// <summary>A shared file as its message describes it: where it is, what it was called, and the key that opens it.</summary>
public sealed record ChatAttachment(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("n")] string Name,
    [property: JsonPropertyName("m")] string Type,
    [property: JsonPropertyName("s")] long Size,
    [property: JsonPropertyName("k")] string Key,
    [property: JsonPropertyName("i")] string Iv);

[JsonSerializable(typeof(ChatContent))]
internal sealed partial class ChatContentJson : JsonSerializerContext;

/// <summary>New chat keys: the private key for this device, and what the portal keeps.</summary>
public sealed record NewChatIdentity(byte[] PrivateKey, ChatIdentityDto Identity);

/// <summary>
/// The encryption of the chat, as the mobile app does it. The portal's chat page does the same in the browser
/// (<c>wwwroot/js/chat/crypto.js</c>); the two must stay in step, which shared test vectors check.
/// <list type="bullet">
/// <item>Every member has an ECDH P-256 key pair. The private key (PKCS #8) is encrypted with AES-256-GCM under a
/// key made from the chat password with PBKDF2-HMAC-SHA256; only that form goes to the portal.</item>
/// <item>Every chat has an AES-256 key per version. For each member it is encrypted with a key agreed between a
/// one-time key pair and the member's public key (ECDH, then HKDF-SHA256).</item>
/// <item>Messages and files are encrypted with AES-256-GCM; a message is bound to its chat, key version and sender.</item>
/// </list>
/// </summary>
public static class ChatCrypto
{
    /// <summary>The PBKDF2 rounds for a new chat password.</summary>
    public const int DefaultIterations = 600_000;

    private const int IvBytes = 12;
    private const int TagBytes = 16;
    private const int PointBytes = 65;
    private static readonly byte[] KeyInfo = "cantibeam-chat-key-v1"u8.ToArray();

    /// <summary>Makes a key pair and wraps its private key with <paramref name="password"/>.</summary>
    public static NewChatIdentity CreateIdentity(string password, int iterations = DefaultIterations)
    {
        using var pair = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var privateKey = pair.ExportPkcs8PrivateKey();
        return new NewChatIdentity(privateKey, Wrap(privateKey, PublicKeyOf(pair), password, iterations));
    }

    /// <summary>Wraps a private key with a (new) chat password, for the portal to keep.</summary>
    public static ChatIdentityDto Wrap(byte[] privateKey, string publicKey, string password, int iterations = DefaultIterations)
    {
        ArgumentNullException.ThrowIfNull(privateKey);
        var salt = RandomNumberGenerator.GetBytes(16);
        var wrapped = Seal(PasswordKey(password, salt, iterations), privateKey, []);
        return new ChatIdentityDto(publicKey, Convert.ToBase64String(wrapped), Convert.ToBase64String(salt), iterations);
    }

    /// <summary>The private key of <paramref name="identity"/>; null when <paramref name="password"/> is not the chat password.</summary>
    public static byte[]? Unlock(ChatIdentityDto identity, string password)
    {
        ArgumentNullException.ThrowIfNull(identity);
        try
        {
            return Open(PasswordKey(password, Convert.FromBase64String(identity.Salt), identity.Iterations), Convert.FromBase64String(identity.WrappedPrivateKey), []);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>A new key for a chat.</summary>
    public static byte[] NewConversationKey() => RandomNumberGenerator.GetBytes(32);

    /// <summary>Encrypts a chat's key for the member with <paramref name="recipientPublicKey"/>.</summary>
    public static string WrapKey(byte[] conversationKey, string recipientPublicKey, Guid conversationId, int version)
    {
        ArgumentNullException.ThrowIfNull(conversationKey);
        var recipientPoint = Convert.FromBase64String(recipientPublicKey);
        using var recipient = ImportPublic(recipientPoint);
        using var oneTime = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var point = Point(oneTime);
        var kek = HKDF.DeriveKey(HashAlgorithmName.SHA256, oneTime.DeriveRawSecretAgreement(recipient.PublicKey), 32, [.. point, .. recipientPoint], KeyInfo);
        return Convert.ToBase64String([.. point, .. Seal(kek, conversationKey, KeyBinding(conversationId, version))]);
    }

    /// <summary>
    /// <see cref="WrapKey"/> for a public key that came from somewhere else: null when that key is no point on the
    /// curve, so one member's unusable key never stops a chat for the others.
    /// </summary>
    public static string? TryWrapKey(byte[] conversationKey, string? recipientPublicKey, Guid conversationId, int version)
    {
        try
        {
            return recipientPublicKey is null ? null : WrapKey(conversationKey, recipientPublicKey, conversationId, version);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or PlatformNotSupportedException)
        {
            return null;
        }
    }

    /// <summary>True when <paramref name="publicKey"/> is a public key a chat key can be encrypted for.</summary>
    public static bool IsPublicKey(string? publicKey)
    {
        try
        {
            if (publicKey is null)
            {
                return false;
            }

            using var key = ImportPublic(Convert.FromBase64String(publicKey));
            return true;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    /// <summary>A chat's key from its envelope; null when it was not made for this private key, chat and version.</summary>
    public static byte[]? UnwrapKey(string envelope, byte[] privateKey, Guid conversationId, int version)
    {
        try
        {
            var bytes = Convert.FromBase64String(envelope);
            if (bytes.Length <= PointBytes)
            {
                return null;
            }

            using var mine = ECDiffieHellman.Create();
            mine.ImportPkcs8PrivateKey(privateKey, out _);
            using var oneTime = ImportPublic(bytes[..PointBytes]);
            var kek = HKDF.DeriveKey(HashAlgorithmName.SHA256, mine.DeriveRawSecretAgreement(oneTime.PublicKey), 32, [.. bytes[..PointBytes], .. Point(mine)], KeyInfo);
            return Open(kek, bytes[PointBytes..], KeyBinding(conversationId, version));
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or PlatformNotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Encrypts what a member wrote, as the body of a message.</summary>
    public static string Encrypt(byte[] conversationKey, Guid conversationId, int version, Guid senderId, ChatContent content)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(content, ChatContentJson.Default.ChatContent);
        return Convert.ToBase64String(Seal(conversationKey, plain, MessageBinding(conversationId, version, senderId)));
    }

    /// <summary>What a message says; null when it cannot be opened with this key (or was changed on the way).</summary>
    public static ChatContent? Decrypt(byte[] conversationKey, Guid conversationId, ChatMessageDto message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message.SenderId is not { } sender || string.IsNullOrEmpty(message.Body))
        {
            return null;
        }

        try
        {
            var plain = Open(conversationKey, Convert.FromBase64String(message.Body), MessageBinding(conversationId, message.KeyVersion, sender));
            return plain is null ? null : JsonSerializer.Deserialize(plain, ChatContentJson.Default.ChatContent);
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Encrypts a file with a key of its own, which goes into the message.</summary>
    public static (byte[] Cipher, string Key, string Iv) EncryptFile(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var key = RandomNumberGenerator.GetBytes(32);
        var sealed_ = Seal(key, data, []);
        return (sealed_[IvBytes..], Convert.ToBase64String(key), Convert.ToBase64String(sealed_[..IvBytes]));
    }

    /// <summary>A shared file's content; null when it does not open with the key in its message.</summary>
    public static byte[]? DecryptFile(byte[] cipher, string key, string iv)
    {
        ArgumentNullException.ThrowIfNull(cipher);
        try
        {
            return Open(Convert.FromBase64String(key), [.. Convert.FromBase64String(iv), .. cipher], []);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// The security code of a public key: thirty digits two members can compare (in person, or on the phone) to be
    /// sure nobody put another key in between.
    /// </summary>
    public static string SecurityCode(string publicKey)
    {
        var hash = SHA256.HashData(Convert.FromBase64String(publicKey));
        var groups = new string[6];
        for (var i = 0; i < groups.Length; i++)
        {
            ulong value = 0;
            for (var b = 0; b < 5; b++)
            {
                value = (value << 8) | hash[i * 5 + b];
            }

            groups[i] = (value % 100000).ToString("D5", System.Globalization.CultureInfo.InvariantCulture);
        }

        return string.Join(' ', groups);
    }

    private static string PublicKeyOf(ECDiffieHellman pair) => Convert.ToBase64String(Point(pair));

    // The public key as the uncompressed point: 4, X, Y.
    private static byte[] Point(ECDiffieHellman pair)
    {
        var q = pair.ExportParameters(false).Q;
        var point = new byte[PointBytes];
        point[0] = 4;
        q.X!.CopyTo(point, 1 + 32 - q.X!.Length);
        q.Y!.CopyTo(point, 33 + 32 - q.Y!.Length);
        return point;
    }

    private static ECDiffieHellman ImportPublic(byte[] point)
    {
        if (point.Length != PointBytes || point[0] != 4)
        {
            throw new FormatException("Not a public key.");
        }

        return ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = point[1..33], Y = point[33..] },
        });
    }

    private static byte[] PasswordKey(string password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes((password ?? string.Empty).Normalize(NormalizationForm.FormKC)), salt, iterations, HashAlgorithmName.SHA256, 32);

    private static byte[] KeyBinding(Guid conversationId, int version) =>
        Encoding.UTF8.GetBytes(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{conversationId:D}:{version}"));

    private static byte[] MessageBinding(Guid conversationId, int version, Guid senderId) =>
        Encoding.UTF8.GetBytes(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{conversationId:D}:{version}:{senderId:D}"));

    // AES-256-GCM: IV, ciphertext, tag.
    private static byte[] Seal(byte[] key, byte[] plain, byte[] binding)
    {
        var result = new byte[IvBytes + plain.Length + TagBytes];
        RandomNumberGenerator.Fill(result.AsSpan(0, IvBytes));
        using var aes = new AesGcm(key, TagBytes);
        aes.Encrypt(result.AsSpan(0, IvBytes), plain, result.AsSpan(IvBytes, plain.Length), result.AsSpan(IvBytes + plain.Length), binding);
        return result;
    }

    private static byte[]? Open(byte[] key, byte[] sealed_, byte[] binding)
    {
        if (sealed_.Length < IvBytes + TagBytes || key.Length != 32)
        {
            return null;
        }

        var plain = new byte[sealed_.Length - IvBytes - TagBytes];
        try
        {
            using var aes = new AesGcm(key, TagBytes);
            aes.Decrypt(sealed_.AsSpan(0, IvBytes), sealed_.AsSpan(IvBytes, plain.Length), sealed_.AsSpan(IvBytes + plain.Length), plain, binding);
            return plain;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
