using ErpPos.Platform.Data;
using ErpPos.Settings.Contracts;
using ErpPos.Settings.Domain;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Settings.Infrastructure;

/// <summary>Printer per print slot for each PC (Settings → Printers → This PC).</summary>
public sealed class DevicePrinterService(ErpPosDbContext db)
{
    /// <summary>Every slot for the PC; slots never saved come back as "default".</summary>
    public async Task<IReadOnlyList<DevicePrinterDto>> GetAsync(Guid deviceId, CancellationToken ct = default)
    {
        var saved = await db.Set<DevicePrinter>().AsNoTracking()
            .Where(p => p.PcDeviceId == deviceId && !p.IsDeleted)
            .ToDictionaryAsync(p => p.Slot, ct).ConfigureAwait(false);
        return PrintSlots.All
            .Select(s => saved.TryGetValue(s.Slot, out var p)
                ? new DevicePrinterDto(p.Slot, (PrintTargetKind)p.TargetKind, p.PrinterName, p.Silent, p.Copies, p.AutoPrint)
                : new DevicePrinterDto(s.Slot, PrintTargetKind.Default, null, false, 1, false))
            .ToList();
    }

    public async Task<SettingsResult> SaveAsync(Guid deviceId, DevicePrinterDto dto, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dto);
        if (!PrintSlots.IsKnown(dto.Slot))
        {
            return SettingsResult.Fail("printer.slot", "Unknown document group.");
        }

        if (!Enum.IsDefined(dto.Kind))
        {
            return SettingsResult.Fail("printer.target", "Choose a printer.");
        }

        var name = dto.PrinterName?.Trim();
        if (dto.Kind != PrintTargetKind.Default && string.IsNullOrEmpty(name))
        {
            return SettingsResult.Fail("printer.target", "Choose a printer.");
        }

        if (name is { Length: > 200 })
        {
            return SettingsResult.Fail("printer.target", "Choose a printer.");
        }

        if (dto.Kind == PrintTargetKind.Server)
        {
            var shared = await db.Set<SharedPrinter>().AnyAsync(p => p.PrinterName == name && p.IsShared && !p.IsDeleted, ct).ConfigureAwait(false);
            if (!shared)
            {
                return SettingsResult.Fail("printer.not_shared", "This printer is not shared on the server.");
            }
        }

        var row = await db.Set<DevicePrinter>().FirstOrDefaultAsync(p => p.PcDeviceId == deviceId && p.Slot == dto.Slot, ct).ConfigureAwait(false);
        if (row is null)
        {
            row = new DevicePrinter(deviceId, dto.Slot);
            db.Add(row);
        }

        row.TargetKind = (int)dto.Kind;
        row.PrinterName = dto.Kind == PrintTargetKind.Default ? null : name;

        // "Default" on a default slot means "show the preview": silent makes no sense there.
        row.Silent = dto.Silent && dto.Kind != PrintTargetKind.Default;
        row.Copies = Math.Clamp(dto.Copies, 1, PrinterService.MaxCopies);
        row.AutoPrint = dto.AutoPrint;
        row.IsDeleted = false;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return SettingsResult.Ok(row.Id);
    }
}
