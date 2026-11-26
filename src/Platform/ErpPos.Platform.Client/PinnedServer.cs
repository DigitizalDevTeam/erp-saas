using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using ErpPos.Platform.Contracts;

namespace ErpPos.Platform.Client;

/// <summary>
/// Checks the server's certificate against the fingerprint this PC pinned at pairing. Before
/// pairing (searching for servers) any server certificate is accepted, but the fingerprint seen
/// is remembered so pairing can prove it (<see cref="ServerTrust.PairingProof"/>).
/// </summary>
/// <param name="pinned">The pinned fingerprint, or null when this PC has not paired yet.</param>
public sealed class PinnedServer(Func<string?> pinned)
{
    /// <summary>Fingerprint of the last server certificate this PC saw.</summary>
    public string? LastSeenFingerprint { get; private set; }

    /// <summary>Use for HttpClient and SignalR WebSockets.</summary>
    public bool Validate(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        if (certificate is null)
        {
            return false;
        }

        using var cert = new X509Certificate2(certificate);
        var seen = ServerTrust.Fingerprint(cert);
        LastSeenFingerprint = seen;

        // The certificate is self-signed and its name won't match the IP: trust comes from the pin, not from a CA.
        var pin = pinned();
        return pin is null || string.Equals(pin, seen, StringComparison.OrdinalIgnoreCase);
    }

    public SocketsHttpHandler CreateHandler() => new()
    {
        SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = Validate },
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    };
}
