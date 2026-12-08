using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ErpPos.Identity.Application;
using ErpPos.Identity.Contracts;
using ErpPos.Identity.Infrastructure;
using ErpPos.Platform.Client;
using ErpPos.Platform.Contracts;
using ErpPos.Platform.Data;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Identity.Tests;

/// <summary>HTTPS pinning and the pairing proof (the code is never sent; the certificate seen is proven).</summary>
public sealed class ServerTrustTests : IDisposable
{
    private const string ServerFp = "A1B2C3D4E5F60718293A4B5C6D7E8F90A1B2C3D4E5F60718293A4B5C6D7E8F90";
    private const string AttackerFp = "FFEEDDCCBBAA99887766554433221100FFEEDDCCBBAA99887766554433221100";

    private readonly ErpPosDbContext _db;
    private readonly PairingCodeStore _codes = new(new SystemClock());
    private readonly DeviceService _devices;

    public ServerTrustTests()
    {
        var options = new DbContextOptionsBuilder<ErpPosDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(new AuditInterceptor(new SystemClock(), new SystemActor()))
            .Options;
        _db = new ErpPosDbContext(options, [new IdentityModel()]);
        _devices = new DeviceService(_db, new SecretHasher(), _codes, new DeviceKeyCache(), new SystemClock(), server: new Fingerprint(ServerFp));
    }

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task PairingWithAProofOfTheRealCertificateWorks()
    {
        var (code, _) = _codes.Create();

        var result = await _devices.PairAsync(new PairRequest(string.Empty, "Caixa 2", "PC-2", 1, ServerTrust.PairingProof($"{code[..3]} {code[3..]}", ServerFp)));

        Assert.True(result.Success);
    }

    [Fact]
    public async Task AProofMadeForAnotherCertificateIsRefused()
    {
        var (code, _) = _codes.Create();

        var result = await _devices.PairAsync(new PairRequest(string.Empty, "Caixa 2", "PC-2", 1, ServerTrust.PairingProof(code, AttackerFp)));

        Assert.Equal("pair.invalid_code", result.ErrorCode);
    }

    [Fact]
    public async Task ThePlainCodeAloneIsNotEnough()
    {
        var (code, _) = _codes.Create();

        var result = await _devices.PairAsync(new PairRequest(code, "Caixa 2", "PC-2", 1));

        Assert.Equal("pair.proof_required", result.ErrorCode);
    }

    [Fact]
    public void FingerprintAndShortCodeComeFromThePublicKey()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var a = new CertificateRequest("CN=a", key, HashAlgorithmName.SHA256).CreateSelfSigned(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddYears(1));
        using var b = new CertificateRequest("CN=b", key, HashAlgorithmName.SHA256).CreateSelfSigned(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddYears(2));

        Assert.Equal(ServerTrust.Fingerprint(a), ServerTrust.Fingerprint(b)); // renewed with the same key: still trusted
        Assert.Matches("^[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{4}$", ServerTrust.ShortCode(ServerTrust.Fingerprint(a)));
    }

    [Fact]
    public void PinnedClientRefusesAnyOtherCertificate()
    {
        using var realKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var real = new CertificateRequest("CN=real", realKey, HashAlgorithmName.SHA256).CreateSelfSigned(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddYears(1));
        using var fake = new CertificateRequest("CN=fake", otherKey, HashAlgorithmName.SHA256).CreateSelfSigned(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddYears(1));
        var pinned = new PinnedServer(() => ServerTrust.Fingerprint(real));
        var unpaired = new PinnedServer(() => null);

        Assert.True(pinned.Validate(this, real, null, System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.False(pinned.Validate(this, fake, null, System.Net.Security.SslPolicyErrors.None));
        Assert.True(unpaired.Validate(this, fake, null, System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.Equal(ServerTrust.Fingerprint(fake), unpaired.LastSeenFingerprint);
    }

    private sealed record Fingerprint(string Value) : IServerFingerprint;
}
