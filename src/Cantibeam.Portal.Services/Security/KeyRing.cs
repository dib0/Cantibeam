using System.Security.Cryptography;
using Cantibeam.Portal.Services.Hosting;
using Microsoft.Extensions.Options;

namespace Cantibeam.Portal.Services.Security;

/// <summary>
/// The portal's master key and the organisations' data keys. A data key (32 random bytes per organisation)
/// encrypts the organisation's files and secrets; it is stored in the database only wrapped (AES-256-GCM) with the
/// master key, which never enters the database.
/// </summary>
public sealed class KeyRing
{
    private const int KeyBytes = 32;
    private const int NonceBytes = 12;
    private const int TagBytes = 16;
    private const byte FormatVersion = 1;

    private readonly byte[] _masterKey;

    public KeyRing(IOptions<PortalOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _masterKey = LoadMasterKey(options.Value);
    }

    /// <summary>For tests: a key ring with this master key.</summary>
    internal KeyRing(byte[] masterKey)
    {
        if (masterKey is not { Length: KeyBytes })
        {
            throw new ArgumentException("The master key must be 32 bytes.", nameof(masterKey));
        }

        _masterKey = masterKey;
    }

    /// <summary>
    /// The secret part of a link that works without signing in (a shared schedule, a calendar feed): derived from
    /// the master key, the purpose, the record and its link version, so nothing secret is stored and a new version
    /// ends the old link.
    /// </summary>
    public string LinkToken(string purpose, Guid id, int version)
    {
        var key = HKDF.DeriveKey(HashAlgorithmName.SHA256, _masterKey, KeyBytes, info: System.Text.Encoding.UTF8.GetBytes("cantibeam-links"));
        var mac = HMACSHA256.HashData(key, System.Text.Encoding.UTF8.GetBytes($"{purpose}|{id:N}|{version}"));
        return Secrets.Base64Url(mac);
    }

    /// <summary>True when <paramref name="token"/> is the link token for these values (compared in constant time).</summary>
    public bool IsLinkToken(string? token, string purpose, Guid id, int version) =>
        version > 0 && token is not null && CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.UTF8.GetBytes(token), System.Text.Encoding.UTF8.GetBytes(LinkToken(purpose, id, version)));

    /// <summary>
    /// Encrypts a secret of the portal itself, one that belongs to no organisation (the administrator's
    /// authenticator secret), with a key derived from the master key.
    /// </summary>
    public byte[] ProtectPortalSecret(byte[] secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        return Protect(secret, PortalKey());
    }

    /// <summary>Decrypts a secret made by <see cref="ProtectPortalSecret"/>; throws when it cannot be opened.</summary>
    public byte[] UnprotectPortalSecret(byte[] data) => Unprotect(data, PortalKey());

    /// <summary>
    /// Bytes that follow from the master key, <paramref name="purpose"/> and <paramref name="value"/> alone: the same
    /// input gives the same bytes, and nothing has to be stored.
    /// </summary>
    public byte[] Derive(string purpose, string value, int length)
    {
        ArgumentNullException.ThrowIfNull(purpose);
        ArgumentNullException.ThrowIfNull(value);
        return HKDF.DeriveKey(HashAlgorithmName.SHA256, _masterKey, length,
            salt: System.Text.Encoding.UTF8.GetBytes(value), info: System.Text.Encoding.UTF8.GetBytes(purpose));
    }

    private byte[] PortalKey() =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, _masterKey, KeyBytes, info: System.Text.Encoding.UTF8.GetBytes("cantibeam-portal-secrets"));

    /// <summary>A new data key, wrapped for storage.</summary>
    public byte[] NewWrappedDataKey() => Protect(RandomNumberGenerator.GetBytes(KeyBytes), _masterKey);

    /// <summary>
    /// The data key from its wrapped form. Throws a <see cref="PortalException"/> of kind
    /// <see cref="PortalErrorKind.Unavailable"/> when it was tampered with or the master key is not the one it was
    /// wrapped with (Portal:MasterKey changed, or keys/master.key replaced). The data is left as it is, so restoring
    /// the original master key makes it readable again.
    /// </summary>
    public byte[] UnwrapDataKey(byte[] wrapped)
    {
        try
        {
            return Unprotect(wrapped, _masterKey);
        }
        catch (CryptographicException ex)
        {
            throw new PortalException(PortalErrorKind.Unavailable, "The organisation's protected data cannot be opened: the portal's master key is not the one it was saved with. Ask the portal administrator to restore the original master key.", ex);
        }
    }

    /// <summary>Encrypts a small secret (an API key) with an organisation's data key.</summary>
    public byte[] ProtectSecret(byte[] wrappedDataKey, string secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        return Protect(System.Text.Encoding.UTF8.GetBytes(secret), UnwrapDataKey(wrappedDataKey));
    }

    /// <summary>Decrypts a secret made by <see cref="ProtectSecret"/>; empty input gives an empty string.</summary>
    public string UnprotectSecret(byte[] wrappedDataKey, byte[] protectedSecret)
    {
        ArgumentNullException.ThrowIfNull(protectedSecret);
        return protectedSecret.Length == 0 ? string.Empty : System.Text.Encoding.UTF8.GetString(Unprotect(protectedSecret, UnwrapDataKey(wrappedDataKey)));
    }

    // Layout: version (1) | nonce (12) | tag (16) | ciphertext.
    private static byte[] Protect(byte[] plain, byte[] key)
    {
        var output = new byte[1 + NonceBytes + TagBytes + plain.Length];
        output[0] = FormatVersion;
        var nonce = output.AsSpan(1, NonceBytes);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(key, TagBytes);
        aes.Encrypt(nonce, plain, output.AsSpan(1 + NonceBytes + TagBytes), output.AsSpan(1 + NonceBytes, TagBytes));
        return output;
    }

    private static byte[] Unprotect(byte[] data, byte[] key)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length < 1 + NonceBytes + TagBytes || data[0] != FormatVersion)
        {
            throw new CryptographicException("Unknown key format.");
        }

        var plain = new byte[data.Length - 1 - NonceBytes - TagBytes];
        using var aes = new AesGcm(key, TagBytes);
        aes.Decrypt(data.AsSpan(1, NonceBytes), data.AsSpan(1 + NonceBytes + TagBytes), data.AsSpan(1 + NonceBytes, TagBytes), plain);
        return plain;
    }

    private static byte[] LoadMasterKey(PortalOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.MasterKey))
        {
            byte[] key;
            try
            {
                key = Convert.FromBase64String(options.MasterKey.Trim());
            }
            catch (FormatException ex)
            {
                throw new InvalidOperationException("Portal:MasterKey must be 32 bytes in base64.", ex);
            }

            return key.Length == KeyBytes ? key : throw new InvalidOperationException("Portal:MasterKey must be 32 bytes in base64.");
        }

        var directory = Path.Combine(options.DataPath, "keys");
        var file = Path.Combine(directory, "master.key");
        Directory.CreateDirectory(directory);
        if (File.Exists(file))
        {
            var stored = File.ReadAllBytes(file);
            return stored.Length == KeyBytes ? stored : throw new InvalidOperationException($"{file} is damaged: it must hold 32 bytes.");
        }

        var created = RandomNumberGenerator.GetBytes(KeyBytes);
        // CreateNew: two instances starting at once cannot both write a key.
        using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            stream.Write(created);
        }

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        return created;
    }
}
