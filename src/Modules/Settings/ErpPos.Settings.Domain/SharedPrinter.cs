using ErpPos.SharedKernel;

namespace ErpPos.Settings.Domain;

/// <summary>
/// A printer installed on the server PC that is offered to the other PCs on the LAN. The server
/// prints the jobs itself, so no Windows printer sharing setup is needed. Only printers marked
/// shared appear on the other PCs.
/// </summary>
public sealed class SharedPrinter : Entity
{
    private SharedPrinter()
    {
    }

    public SharedPrinter(string printerName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(printerName);
        PrinterName = printerName;
        Label = printerName;
    }

    /// <summary>Windows printer name on the server PC.</summary>
    public string PrinterName { get; private set; } = string.Empty;

    /// <summary>Friendly name shown on the PCs, e.g. "Laser escritório" or "Talão caixa 1".</summary>
    public string Label { get; set; } = string.Empty;

    public bool IsShared { get; set; }
}
