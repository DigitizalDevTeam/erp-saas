using ErpPos.SharedKernel;

namespace ErpPos.Settings.Domain;

/// <summary>
/// One PC's printer for one print slot (e.g. "POS receipt → EPSON TM-T20, no preview"). Kept on
/// the server so the settings survive a reinstall of the PC and an admin sees them in one place.
/// </summary>
public sealed class DevicePrinter : Entity
{
    private DevicePrinter()
    {
    }

    public DevicePrinter(Guid deviceId, string slot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(slot);
        PcDeviceId = deviceId;
        Slot = slot;
    }

    /// <summary>The PC these settings belong to (not the audit DeviceId, which records who last saved).</summary>
    public Guid PcDeviceId { get; private set; }

    public string Slot { get; private set; } = string.Empty;

    /// <summary>0 default, 1 this PC, 2 server (PrintTargetKind).</summary>
    public int TargetKind { get; set; }

    public string? PrinterName { get; set; }

    public bool Silent { get; set; }

    public int Copies { get; set; } = 1;

    public bool AutoPrint { get; set; }
}
