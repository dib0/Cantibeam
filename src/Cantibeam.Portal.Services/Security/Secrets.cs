using System.Security.Cryptography;
using System.Text;

namespace Cantibeam.Portal.Services.Security;

/// <summary>Random tokens and their stored hashes.</summary>
public static class Secrets
{
    /// <summary>A new random token: 32 bytes, base64url (43 characters).</summary>
    public static string NewToken() => Base64Url(RandomNumberGenerator.GetBytes(32));

    /// <summary>
    /// The SHA-256 of a token as lower-case hex: what is stored. Tokens are random and long, so a fast hash is
    /// enough (no salt or slow hash needed, unlike passwords).
    /// </summary>
    public static string Hash(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }

    /// <summary>The PKCE S256 challenge of a code verifier (RFC 7636 section 4.2).</summary>
    public static string PkceChallenge(string verifier)
    {
        ArgumentNullException.ThrowIfNull(verifier);
        return Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
    }

    /// <summary>True for a PKCE code verifier of the allowed length and characters (RFC 7636 section 4.1).</summary>
    public static bool IsValidPkceVerifier(string? verifier) =>
        verifier is { Length: >= 43 and <= 128 } && verifier.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or '~');

    /// <summary>Compares two strings in constant time.</summary>
    public static bool FixedTimeEquals(string a, string b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
    }

    internal static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
