namespace Cantibeam.Portal.Infrastructure;

/// <summary>Names of the rate limits (per client address).</summary>
public static class RateLimits
{
    /// <summary>Sign-in, registration, password reset and the OAuth token endpoint: 20 a minute.</summary>
    public const string Sensitive = "sensitive";

    /// <summary>The sync API: 600 calls a minute.</summary>
    public const string Api = "api";
}
