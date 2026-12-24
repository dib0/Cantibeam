using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Cantibeam.Portal.Services.Security;

/// <summary>
/// Time-based one-time codes for an authenticator app (RFC 6238 with its usual settings: HMAC-SHA1, six digits, a
/// new code every 30 seconds). Members' two-step verification goes through ASP.NET Core Identity; this is for the
/// administrator's account, which is not an Identity account.
/// </summary>
public static class Totp
{
    /// <summary>The number of digits in a code.</summary>
    public const int Digits = 6;

    /// <summary>How long one code lasts.</summary>
    public static readonly TimeSpan Step = TimeSpan.FromSeconds(30);

    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    /// <summary>The number of the time step that holds <paramref name="time"/>.</summary>
    public static long StepAt(DateTimeOffset time) => time.ToUnixTimeSeconds() / (long)Step.TotalSeconds;

    /// <summary>The code of <paramref name="step"/> for <paramref name="secret"/>.</summary>
    public static string Code(byte[] secret, long step)
    {
        ArgumentNullException.ThrowIfNull(secret);
        Span<byte> counter = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, step);
#pragma warning disable CA5350 // Authenticator apps use HMAC-SHA1; its known weaknesses do not affect it as a MAC.
        var hash = HMACSHA1.HashData(secret, counter);
#pragma warning restore CA5350
        var offset = hash[^1] & 0x0f;
        var value = ((hash[offset] & 0x7f) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (value % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The time step whose code is <paramref name="code"/>, or null when it is not right. The step before and after
    /// the current one count too (clocks differ a little). Steps up to <paramref name="usedStep"/> are refused, so a
    /// code that was used cannot be used again. Spaces and dashes in the code are ignored.
    /// </summary>
    public static long? Verify(byte[] secret, string? code, DateTimeOffset now, long usedStep = 0)
    {
        ArgumentNullException.ThrowIfNull(secret);
        var digits = new string([.. (code ?? string.Empty).Where(c => c is not (' ' or '-'))]);
        if (digits.Length != Digits || !digits.All(char.IsAsciiDigit))
        {
            return null;
        }

        var current = StepAt(now);
        long? found = null;
        for (var step = current - 1; step <= current + 1; step++)
        {
            // Every candidate is compared, in constant time, so the answer's timing says nothing about the code.
            var matches = CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Code(secret, step)), Encoding.ASCII.GetBytes(digits));
            if (matches && step > usedStep)
            {
                found = step;
            }
        }

        return found;
    }

    /// <summary>The secret as authenticator apps take it: base32 without padding (RFC 4648).</summary>
    public static string Base32(byte[] secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        var text = new StringBuilder((secret.Length * 8 + 4) / 5);
        var buffer = 0;
        var bits = 0;
        foreach (var b in secret)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                text.Append(Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }

        if (bits > 0)
        {
            text.Append(Alphabet[(buffer << (5 - bits)) & 31]);
        }

        return text.ToString();
    }

    /// <summary>The address a QR code holds, with which an authenticator app adds the account.</summary>
    public static Uri SetupUri(string issuer, string account, byte[] secret) =>
        new($"otpauth://totp/{Uri.EscapeDataString(issuer)}:{Uri.EscapeDataString(account)}?secret={Base32(secret)}&issuer={Uri.EscapeDataString(issuer)}&digits={Digits}");
}
