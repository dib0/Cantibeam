using System.Security.Cryptography.X509Certificates;
using Cantibeam.App.Services;

namespace Cantibeam.App.Tests.Services;

public sealed class RemoteCertificateTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-cert-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string FilePath => Path.Combine(_dir, "remote-certificate.pfx.protected");

    [Fact]
    public void A_certificate_is_made_once_and_reused()
    {
        Assert.Null(RemoteCertificate.TryFingerprint(FilePath));

        using var first = RemoteCertificate.LoadOrCreate(FilePath);
        Assert.True(first.HasPrivateKey);
        Assert.Contains("Cantibeam remote control", first.Subject, StringComparison.Ordinal);
        var names = first.Extensions.OfType<X509SubjectAlternativeNameExtension>().Single();
        Assert.Contains("localhost", names.EnumerateDnsNames());
        Assert.Contains(System.Net.IPAddress.Loopback, names.EnumerateIPAddresses());
        Assert.True(first.NotAfter > DateTime.Now.AddDays(700));

        // Started again: the same certificate, so phones that accepted it are not asked again.
        using var again = RemoteCertificate.LoadOrCreate(FilePath);
        Assert.Equal(first.Thumbprint, again.Thumbprint);
        var fingerprint = RemoteCertificate.TryFingerprint(FilePath);
        Assert.Equal(RemoteCertificate.Fingerprint(first), fingerprint);
        Assert.Matches("^([0-9A-F]{2}:){31}[0-9A-F]{2}$", fingerprint);

        // The key is not stored readable on Windows.
        if (OperatingSystem.IsWindows())
        {
            Assert.StartsWith("dpapi:", File.ReadAllText(FilePath), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void An_expiring_or_damaged_certificate_is_replaced()
    {
        using var first = RemoteCertificate.LoadOrCreate(FilePath);

        // A month before it ends, a new one is made.
        using var renewed = RemoteCertificate.LoadOrCreate(FilePath, DateTimeOffset.Now + RemoteCertificate.Lifetime - TimeSpan.FromDays(10));
        Assert.NotEqual(first.Thumbprint, renewed.Thumbprint);

        File.WriteAllText(FilePath, "dpapi:not a certificate");
        Assert.Null(RemoteCertificate.TryFingerprint(FilePath));
        using var replaced = RemoteCertificate.LoadOrCreate(FilePath);
        Assert.True(replaced.HasPrivateKey);
    }
}
