using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography;
using Cantibeam.Core.Security;

namespace Cantibeam.App.Services;

/// <summary>
/// The certificate the remote control is served with over HTTPS. Cantibeam makes it itself (self-signed),
/// so a phone shows a warning the first time; it is kept and reused, so that warning is accepted once.
/// The file is encrypted for the Windows account like the AI keys (elsewhere only encoded, in the private
/// data folder). A new one is made when it is damaged or about to expire.
/// </summary>
public static class RemoteCertificate
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(2 * 365);
    private static readonly TimeSpan RenewBefore = TimeSpan.FromDays(30);

    /// <summary>Loads the certificate from <paramref name="path"/>, or makes and saves a new one.</summary>
    public static X509Certificate2 LoadOrCreate(string path, DateTimeOffset? now = null)
    {
        var at = now ?? DateTimeOffset.Now;
        if (TryLoad(path) is { } existing)
        {
            if (existing.NotAfter - RenewBefore > at.LocalDateTime && existing.NotBefore <= at.LocalDateTime)
            {
                return existing;
            }

            existing.Dispose();
        }

        var pfx = Create(at);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, ApiKeyProtector.Protect(Convert.ToBase64String(pfx)));
        return Load(pfx);
    }

    /// <summary>The SHA-256 fingerprint as browsers show it (AB:CD:...).</summary>
    public static string Fingerprint(X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        return string.Join(':', certificate.GetCertHash(HashAlgorithmName.SHA256).Select(b => b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture)));
    }

    /// <summary>The fingerprint of the saved certificate, or null when there is none (yet).</summary>
    public static string? TryFingerprint(string path)
    {
        using var certificate = TryLoad(path);
        return certificate is null ? null : Fingerprint(certificate);
    }

    private static X509Certificate2? TryLoad(string path)
    {
        try
        {
            return File.Exists(path) && ApiKeyProtector.Unprotect(File.ReadAllText(path)) is { Length: > 0 } text
                ? Load(Convert.FromBase64String(text))
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or CryptographicException)
        {
            return null; // Damaged, or encrypted for another account: make a new one.
        }
    }

    // Loaded from PKCS#12 bytes so the private key is usable by the TLS stack (on Windows a key made in
    // memory is not).
    private static X509Certificate2 Load(byte[] pfx) => X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.UserKeySet);

    private static byte[] Create(DateTimeOffset now)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Cantibeam remote control, O=Cantibeam", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        names.AddDnsName(Environment.MachineName);
        names.AddIpAddress(IPAddress.Loopback);
        foreach (var address in LocalAddresses())
        {
            names.AddIpAddress(address);
        }

        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false)); // Server authentication.
        using var certificate = request.CreateSelfSigned(now.AddDays(-1), now.Add(Lifetime));
        return certificate.Export(X509ContentType.Pkcs12);
    }

    private static IEnumerable<IPAddress> LocalAddresses()
    {
        try
        {
            return [.. NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses.Select(a => a.Address))
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
                .Distinct()];
        }
        catch (NetworkInformationException)
        {
            return [];
        }
    }
}
