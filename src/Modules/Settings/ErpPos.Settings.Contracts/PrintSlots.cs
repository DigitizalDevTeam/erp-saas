namespace ErpPos.Settings.Contracts;

/// <summary>
/// What a PC can assign a printer to (PRINT-DOCUMENTS "printer per document type"). Documents are
/// grouped so a PC is set up in a minute: each slot has a fixed paper format, and the two
/// defaults cover every slot left on "same as default".
/// </summary>
public static class PrintSlots
{
    public const string A4Default = "a4_default";
    public const string RollDefault = "roll_default";

    public const string Sales = "sales";
    public const string Purchases = "purchases";
    public const string Inventory = "inventory";
    public const string Accounting = "accounting";
    public const string Hr = "hr";
    public const string Reports = "reports";

    public const string PosReceipt = "pos_receipt";
    public const string PosBill = "pos_bill";
    public const string KitchenTicket = "kitchen_ticket";
    public const string TillSlips = "till_slips";

    /// <summary>Product labels (50 × 30 mm label printer). "Same as default" falls back to the A4 default.</summary>
    public const string Labels = "labels";

    /// <summary>All slots in screen order, with their paper format ("a4" or "roll80").</summary>
    public static IReadOnlyList<(string Slot, string Format)> All { get; } =
    [
        (A4Default, "a4"),
        (Sales, "a4"),
        (Purchases, "a4"),
        (Inventory, "a4"),
        (Accounting, "a4"),
        (Hr, "a4"),
        (Reports, "a4"),
        (RollDefault, "roll80"),
        (PosReceipt, "roll80"),
        (PosBill, "roll80"),
        (KitchenTicket, "roll80"),
        (TillSlips, "roll80"),
        (Labels, "label"),
    ];

    public static bool IsKnown(string slot) => All.Any(s => s.Slot == slot);

    public static bool IsDefault(string slot) => slot is A4Default or RollDefault;

    public static string FormatOf(string slot) => All.FirstOrDefault(s => s.Slot == slot).Format ?? "a4";

    public static string DefaultFor(string slot) => FormatOf(slot) == "roll80" ? RollDefault : A4Default;

    /// <summary>The slot a document type prints through (types from the numbering list).</summary>
    public static string ForDocumentType(string documentType) => documentType switch
    {
        "invoice" or "proforma" or "quotation" or "proposal" or "delivery_note" or "credit_note" or "debit_note" or "receipt" => Sales,
        "purchase_order" or "purchase_quotation" or "purchase_proforma" or "goods_received" or "bill" or "bill_credit_note" or "expense" => Purchases,
        "stock_transfer" or "stock_adjustment" => Inventory,
        "journal" => Accounting,
        "pos_cash_sale" or "pos_credit_sale" or "pos_internal" or "pos_return" => PosReceipt,
        "pos_bill" => PosBill,
        "pos_shift" => TillSlips,
        "kitchen_ticket" => KitchenTicket,
        _ => A4Default,
    };
}

public static class DevicePrinterApi
{
    /// <summary>The calling PC's printer settings (GET any user; PUT needs settings.manage).</summary>
    public const string ThisPc = "/api/v1/printers/this-pc";
}

/// <summary>Where a slot prints.</summary>
public enum PrintTargetKind
{
    /// <summary>Default slots: show the preview and let the user pick. Other slots: use the format's default.</summary>
    Default = 0,

    /// <summary>A printer installed on this PC.</summary>
    ThisPc = 1,

    /// <summary>A printer shared by the server PC.</summary>
    Server = 2,
}

/// <param name="Silent">Print straight away without the preview window.</param>
/// <param name="AutoPrint">Print automatically when the document is saved.</param>
public sealed record DevicePrinterDto(string Slot, PrintTargetKind Kind, string? PrinterName, bool Silent, int Copies, bool AutoPrint);
