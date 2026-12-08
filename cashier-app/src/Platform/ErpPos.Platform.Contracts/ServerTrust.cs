using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace ErpPos.Platform.Contracts;

/// <summary>
/// How PCs trust the server (PLAN §2.3): the Hub serves HTTPS with its own certificate; a PC
/// remembers ("pins") that certificate's fingerprint when it pairs and refuses any other.
/// During pairing the PC proves which certificate it saw by signing the fingerprint with the
/// pairing code, so a machine in the middle (with a different certificate) can't pair a PC to itself.
/// </summary>
public static class ServerTrust
{
    /// <summary>SHA-256 of the certificate's public key (hex). Stays the same if the certificate is renewed with the same key.</summary>
    public static string Fingerprint(X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        return Convert.ToHexString(SHA256.HashData(certificate.PublicKey.ExportSubjectPublicKeyInfo()));
    }

    /// <summary>Short code people compare by eye on the server card and the pairing screen, e.g. "4F2A-91C3-0B7E-D518".</summary>
    public static string ShortCode(string fingerprint)
    {
        ArgumentNullException.ThrowIfNull(fingerprint);
        var hex = fingerprint.Length >= 16 ? fingerprint[..16] : fingerprint;
        return string.Join('-', Enumerable.Range(0, hex.Length / 4).Select(i => hex.Substring(i * 4, 4)));
    }

    /// <summary>
    /// Proof that the PC talks to the server that showed the pairing code: HMAC(code, fingerprint
    /// seen). The PC sends only this proof, never the code itself, so a server in the middle does
    /// not learn the code; people also compare <see cref="ShortCode"/> on both screens.
    /// </summary>
    public static string PairingProof(string pairingCode, string fingerprint)
    {
        ArgumentNullException.ThrowIfNull(pairingCode);
        ArgumentNullException.ThrowIfNull(fingerprint);
        return Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(new string(pairingCode.Where(char.IsAsciiDigit).ToArray())), Encoding.UTF8.GetBytes(fingerprint.ToUpperInvariant())));
    }

    /// <summary>Constant-time comparison of two proofs.</summary>
    public static bool ProofMatches(string? expected, string? actual) =>
        expected is not null && actual is not null && expected.Length == actual.Length
        && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(actual.ToUpperInvariant()));
}
