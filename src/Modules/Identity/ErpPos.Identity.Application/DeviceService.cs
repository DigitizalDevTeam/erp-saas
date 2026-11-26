using System.Collections.Concurrent;
using System.Security.Cryptography;
using ErpPos.Identity.Contracts;
using ErpPos.Identity.Domain;
using ErpPos.Platform.Data;
using ErpPos.Platform.Contracts;
using ErpPos.Platform.Data.Platform;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Identity.Application;

/// <summary>Pairing PCs with the server and checking their device key on every request.</summary>
public sealed class DeviceService(
    ErpPosDbContext db, SecretHasher hasher, PairingCodeStore codes, DeviceKeyCache cache, IClock clock,
    INotifier? notifier = null, IServerFingerprint? server = null)
{
    public PairingCodeResult CreatePairingCode()
    {
        var (code, expires) = codes.Create();
        return new PairingCodeResult(code, expires);
    }

    public async Task<PairResult> PairAsync(PairRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.DeviceName))
        {
            return new PairResult(false, null, null, "pair.name_required");
        }

        // With HTTPS the PC proves which server certificate it saw (and never sends the code itself).
        string? error;
        if (server is not null)
        {
            if (string.IsNullOrEmpty(request.ServerProof))
            {
                return new PairResult(false, null, null, "pair.proof_required");
            }

            error = codes.TryConsumeMatching(code => ServerTrust.ProofMatches(ServerTrust.PairingProof(code, server.Value), request.ServerProof));
        }
        else
        {
            error = codes.TryConsume(request.Code);
        }

        if (error is not null)
        {
            return new PairResult(false, null, null, error);
        }

        var kind = Enum.IsDefined(typeof(DeviceKind), request.Kind) ? (DeviceKind)request.Kind : DeviceKind.BackOffice;
        return await CreateDeviceAsync(request.DeviceName, request.MachineName, kind, ct).ConfigureAwait(false);
    }

    /// <summary>The server PC pairs itself; the endpoint only allows this from localhost.</summary>
    public Task<PairResult> PairLocalAsync(PairLocalRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return CreateDeviceAsync(request.DeviceName, request.MachineName, DeviceKind.Pos, ct);
    }

    /// <summary>True when the device exists, is not revoked and the key matches. Results are cached briefly.</summary>
    public async Task<bool> IsValidAsync(Guid deviceId, string? key, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(key))
        {
            return false;
        }

        if (cache.TryGet(deviceId, key, out var cached))
        {
            return cached;
        }

        var device = await db.Set<Device>().AsNoTracking().FirstOrDefaultAsync(d => d.Id == deviceId, ct).ConfigureAwait(false);
        var valid = device is { IsRevoked: false } && hasher.Verify(device.KeyHash, key);
        cache.Set(deviceId, key, valid);

        if (valid)
        {
            // Last-seen is informational; update at most once a minute per device.
            var now = clock.UtcNow.UtcDateTime;
            if (device!.LastSeenAtUtc is null || now - device.LastSeenAtUtc > TimeSpan.FromMinutes(1))
            {
                await db.Set<Device>().Where(d => d.Id == deviceId)
                    .ExecuteUpdateAsync(s => s.SetProperty(d => d.LastSeenAtUtc, now), ct).ConfigureAwait(false);
            }
        }

        return valid;
    }

    public async Task<IReadOnlyList<DeviceSummary>> ListAsync(CancellationToken ct = default) =>
        (await db.Set<Device>().AsNoTracking().OrderBy(d => d.Name).ToListAsync(ct).ConfigureAwait(false))
        .Select(d => new DeviceSummary(
            d.Id, d.Name, d.MachineName, (int)d.Kind,
            new DateTimeOffset(d.PairedAtUtc, TimeSpan.Zero),
            d.LastSeenAtUtc is { } seen ? new DateTimeOffset(seen, TimeSpan.Zero) : null,
            d.IsRevoked))
        .ToList();

    public async Task<bool> RevokeAsync(Guid deviceId, CancellationToken ct = default)
    {
        var device = await db.Set<Device>().FirstOrDefaultAsync(d => d.Id == deviceId, ct).ConfigureAwait(false);
        if (device is null)
        {
            return false;
        }

        device.Revoke(clock.UtcNow.UtcDateTime);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        cache.Forget(deviceId);
        return true;
    }

    private async Task<PairResult> CreateDeviceAsync(string name, string machineName, DeviceKind kind, CancellationToken ct)
    {
        var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var device = new Device(name, machineName ?? string.Empty, kind, hasher.Hash(key), clock.UtcNow.UtcDateTime);
        db.Add(device);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        if (notifier is not null)
        {
            // A new PC on the network is worth knowing about: admins can revoke it if unexpected.
            await notifier.NotifyPermissionAsync("devices.manage",
                new NotificationMessage("device.paired", "Notify_device_paired", name, "server"), ct).ConfigureAwait(false);
        }

        return new PairResult(true, device.Id, key, null);
    }
}

/// <summary>Short cache of device key checks, so hashing doesn't run on every request.</summary>
public sealed class DeviceKeyCache
{
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(2);
    private readonly ConcurrentDictionary<Guid, (string Key, bool Valid, DateTimeOffset At)> _entries = new();

    public bool TryGet(Guid deviceId, string key, out bool valid)
    {
        if (_entries.TryGetValue(deviceId, out var e) && e.Key == key && DateTimeOffset.UtcNow - e.At < Ttl)
        {
            valid = e.Valid;
            return true;
        }

        valid = false;
        return false;
    }

    public void Set(Guid deviceId, string key, bool valid) => _entries[deviceId] = (key, valid, DateTimeOffset.UtcNow);

    public void Forget(Guid deviceId) => _entries.TryRemove(deviceId, out _);

    /// <summary>After a restore the device table is different: check every key again.</summary>
    public void Clear() => _entries.Clear();
}

/// <summary>The fingerprint of the server's HTTPS certificate (from the Hub); pairing checks the PC's proof against it.</summary>
public interface IServerFingerprint
{
    string Value { get; }
}
