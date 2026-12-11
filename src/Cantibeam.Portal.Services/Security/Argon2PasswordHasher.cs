using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Cantibeam.Portal.Data.Entities;
using Konscious.Security.Cryptography;
using Microsoft.AspNetCore.Identity;

namespace Cantibeam.Portal.Services.Security;

/// <summary>Argon2id cost settings.</summary>
/// <param name="MemoryKiB">Memory per hash in KiB.</param>
/// <param name="Iterations">Passes over the memory.</param>
/// <param name="Parallelism">Lanes.</param>
public sealed record Argon2Parameters(int MemoryKiB, int Iterations, int Parallelism)
{
    /// <summary>OWASP's recommended minimum for Argon2id (2025): 19 MiB, 2 iterations, 1 lane.</summary>
    public static Argon2Parameters Default { get; } = new(19 * 1024, 2, 1);
}

/// <summary>
/// Hashes passwords with Argon2id in the PHC string format
/// (<c>$argon2id$v=19$m=19456,t=2,p=1$&lt;salt&gt;$&lt;hash&gt;</c>). A hash made with weaker settings than the
/// current ones verifies as <see cref="PasswordVerificationResult.SuccessRehashNeeded"/>, so Identity upgrades it
/// at the next sign-in.
/// </summary>
public sealed class Argon2PasswordHasher(Argon2Parameters parameters) : IPasswordHasher<PortalUser>
{
    private const int SaltBytes = 16;
    private const int HashBytes = 32;
    private const string Prefix = "$argon2id$v=19$";

    // Refuse stored settings beyond these, so a tampered hash cannot make sign-in use gigabytes of memory.
    private const int MaxMemoryKiB = 1024 * 1024;
    private const int MaxIterations = 20;
    private const int MaxParallelism = 16;

    public Argon2PasswordHasher()
        : this(Argon2Parameters.Default)
    {
    }

    public string HashPassword(PortalUser user, string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Compute(password, salt, parameters, HashBytes);
        return string.Create(CultureInfo.InvariantCulture,
            $"{Prefix}m={parameters.MemoryKiB},t={parameters.Iterations},p={parameters.Parallelism}${Encode(salt)}${Encode(hash)}");
    }

    public PasswordVerificationResult VerifyHashedPassword(PortalUser user, string hashedPassword, string providedPassword)
    {
        if (string.IsNullOrEmpty(hashedPassword) || providedPassword is null || !TryParse(hashedPassword, out var stored, out var salt, out var expected))
        {
            return PasswordVerificationResult.Failed;
        }

        var actual = Compute(providedPassword, salt, stored, expected.Length);
        if (!CryptographicOperations.FixedTimeEquals(actual, expected))
        {
            return PasswordVerificationResult.Failed;
        }

        return stored.MemoryKiB < parameters.MemoryKiB || stored.Iterations < parameters.Iterations || stored.Parallelism < parameters.Parallelism
            ? PasswordVerificationResult.SuccessRehashNeeded
            : PasswordVerificationResult.Success;
    }

    private static byte[] Compute(string password, byte[] salt, Argon2Parameters cost, int length)
    {
        using var argon = new Argon2id(Encoding.UTF8.GetBytes(password))
        {
            Salt = salt,
            MemorySize = cost.MemoryKiB,
            Iterations = cost.Iterations,
            DegreeOfParallelism = cost.Parallelism,
        };
        return argon.GetBytes(length);
    }

    internal static bool TryParse(string text, out Argon2Parameters cost, out byte[] salt, out byte[] hash)
    {
        cost = Argon2Parameters.Default;
        salt = [];
        hash = [];
        if (!text.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var parts = text[Prefix.Length..].Split('$');
        if (parts.Length != 3)
        {
            return false;
        }

        var settings = parts[0].Split(',').Select(p => p.Split('=')).ToList();
        if (settings.Count != 3 || settings.Any(p => p.Length != 2)
            || settings[0][0] != "m" || settings[1][0] != "t" || settings[2][0] != "p"
            || !int.TryParse(settings[0][1], NumberStyles.None, CultureInfo.InvariantCulture, out var memory)
            || !int.TryParse(settings[1][1], NumberStyles.None, CultureInfo.InvariantCulture, out var iterations)
            || !int.TryParse(settings[2][1], NumberStyles.None, CultureInfo.InvariantCulture, out var lanes)
            || memory is < 8 or > MaxMemoryKiB || iterations is < 1 or > MaxIterations || lanes is < 1 or > MaxParallelism)
        {
            return false;
        }

        try
        {
            salt = Decode(parts[1]);
            hash = Decode(parts[2]);
        }
        catch (FormatException)
        {
            return false;
        }

        cost = new Argon2Parameters(memory, iterations, lanes);
        return salt.Length >= 8 && hash.Length is >= 16 and <= 64;
    }

    // PHC strings use base64 without padding.
    private static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=');

    private static byte[] Decode(string text) => Convert.FromBase64String(text.PadRight(text.Length + ((4 - (text.Length % 4)) % 4), '='));
}
