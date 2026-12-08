using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace ErpPos.Platform.Hub.Auth;

/// <summary>
/// The Hub's HTTPS certificate: made once on first start (self-signed, ECDSA P-256, 20 years) and
/// kept in the data folder next to the token key. PCs don't trust it through a certificate
/// authority; they pin its fingerprint when they pair (see ServerTrust).
/// </summary>
public static class ServerCertificate
{
    private const string FileName = "server-certificate.pfx";

    public static X509Certificate2 LoadOrCreate(string dataDirectory, string serverName)
    {
        Directory.CreateDirectory(dataDirectory);
        var path = Path.Combine(dataDirectory, FileName);
        if (!File.Exists(path))
        {
            File.WriteAllBytes(path, Create(serverName));
        }

        // Not EphemeralKeySet: Windows' TLS (SChannel) can only use keys loaded into a key container.
        return X509CertificateLoader.LoadPkcs12FromFile(path, password: null, X509KeyStorageFlags.DefaultKeySet);
    }

    private static byte[] Create(string serverName)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN=ERPPOS Hub {serverName}", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        names.AddDnsName(serverName);
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], critical: false)); // server auth
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(20));
        return cert.Export(X509ContentType.Pkcs12);
    }
}
