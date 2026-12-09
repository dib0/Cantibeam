using System.Security.Cryptography;
using System.Text;

namespace Cantibeam.Core.Security;

/// <summary>
/// Keeps API keys and the MCP token out of settings.json in plain text. On Windows they are encrypted with DPAPI for the
/// current Windows user, so a copied settings file is useless elsewhere. Other systems have no such store
/// built in; there the key is only encoded and relies on the settings folder being private to the user.
/// </summary>
public static class ApiKeyProtector
{
    private const string DpapiPrefix = "dpapi:";
    private const string PlainPrefix = "plain:";
    private static readonly byte[] Entropy = "Cantibeam translation API key"u8.ToArray();

    public static string Protect(string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        var bytes = Encoding.UTF8.GetBytes(key);
        if (OperatingSystem.IsWindows())
        {
            return DpapiPrefix + Convert.ToBase64String(ProtectedData.Protect(bytes, Entropy, DataProtectionScope.CurrentUser));
        }

        return PlainPrefix + Convert.ToBase64String(bytes);
    }

    /// <summary>The key, or null when it cannot be read (another user or computer, or damaged).</summary>
    public static string? Unprotect(string? stored)
    {
        if (string.IsNullOrEmpty(stored))
        {
            return null;
        }

        try
        {
            if (stored.StartsWith(DpapiPrefix, StringComparison.Ordinal))
            {
                return OperatingSystem.IsWindows()
                    ? Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(stored[DpapiPrefix.Length..]), Entropy, DataProtectionScope.CurrentUser))
                    : null;
            }

            if (stored.StartsWith(PlainPrefix, StringComparison.Ordinal))
            {
                return Encoding.UTF8.GetString(Convert.FromBase64String(stored[PlainPrefix.Length..]));
            }
        }
        catch (FormatException)
        {
        }
        catch (CryptographicException)
        {
        }

        return null;
    }
}
