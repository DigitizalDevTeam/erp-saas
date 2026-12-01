using System.Globalization;
using ErpPos.SharedKernel;

namespace ErpPos.Settings.Domain;

/// <summary>
/// A number series (PLAN §3.4). One <b>template</b> row per document type (no fiscal year, no device)
/// holds the prefix and padding set in Settings → Numbering. Actual numbering happens in
/// <b>running</b> rows per document type + fiscal year (+ POS till), created from the template on first use.
/// Numbers are handed out under a row lock by the Hub, so two tills never get the same number
/// (erp-saas used max + 1 — AUDIT D8).
/// </summary>
public sealed class DocumentSeries : Entity
{
    private DocumentSeries()
    {
    }

    public DocumentSeries(string documentType, string prefix, int padding, int? fiscalYear, Guid? tillId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentType);
        DocumentType = documentType;
        FiscalYear = fiscalYear;
        TillId = tillId;
        SetFormat(prefix, padding);
        NextNumber = 1;
    }

    /// <summary>e.g. "invoice", "pos_cash_sale".</summary>
    public string DocumentType { get; private set; } = string.Empty;

    public string Prefix { get; private set; } = string.Empty;

    /// <summary>Digits in the number part, e.g. 5 → 00012.</summary>
    public int Padding { get; private set; } = 5;

    /// <summary>Null on the template row.</summary>
    public int? FiscalYear { get; private set; }

    /// <summary>The POS till (paired device) for till series; null for back-office series.</summary>
    public Guid? TillId { get; private set; }

    public long NextNumber { get; private set; }

    public bool IsTemplate => FiscalYear is null;

    public void SetFormat(string prefix, int padding)
    {
        if (padding is < 1 or > 10)
        {
            throw new ArgumentOutOfRangeException(nameof(padding), "Padding must be 1 to 10 digits.");
        }

        Prefix = (prefix ?? string.Empty).Trim();
        Padding = padding;
    }

    /// <summary>Takes the next number and returns it formatted, e.g. "FT00012".</summary>
    public string Take()
    {
        var formatted = Format(NextNumber);
        NextNumber++;
        return formatted;
    }

    public string Format(long number) =>
        Prefix + number.ToString(CultureInfo.InvariantCulture).PadLeft(Padding, '0');
}

/// <summary>Document types with their default prefixes (Portuguese / Mozambique style; editable in Settings).</summary>
public static class DocumentTypes
{
    public static IReadOnlyList<(string Type, string Prefix, string Module)> Defaults { get; } =
    [
        ("invoice", "FT", "sales"),
        ("invoice_receipt", "FR", "sales"),
        ("proforma", "FP", "sales"),
        ("quotation", "OR", "sales"),
        ("proposal", "PR", "sales"),
        ("delivery_note", "GR", "sales"),
        ("credit_note", "NC", "sales"),
        ("debit_note", "ND", "sales"),
        ("receipt", "RC", "sales"),
        ("purchase_order", "EC", "purchases"),
        ("purchase_quotation", "PC", "purchases"),
        ("purchase_proforma", "PFC", "purchases"),
        ("goods_received", "GRC", "purchases"),
        ("bill", "FC", "purchases"),
        ("bill_credit_note", "NCF", "purchases"),
        ("bill_debit_note", "NDF", "purchases"),
        ("supplier_payment", "PF", "purchases"),
        ("expense", "DSP", "purchases"),
        ("pos_cash_sale", "#PDV", "pos"),
        ("pos_credit_sale", "#CRD", "pos"),
        ("pos_internal", "#INT", "pos"),
        ("pos_return", "#DEV", "pos"),
        ("pos_shift", "#TUR", "pos"),
        ("pos_bill", "VAD", "pos"),
        ("journal", "LJ", "accounting"),
        ("cash_receipt", "RT", "treasury"),
        ("cash_payment", "PT", "treasury"),
        ("cash_transfer", "TT", "treasury"),
        ("stock_transfer", "TR", "inventory"),
        ("stock_adjustment", "AJ", "inventory"),
        ("stock_receipt", "ENT", "inventory"),
        ("stock_count", "CNT", "inventory"),
        ("production_order", "OP", "inventory"),
        ("buffet_event", "BUF", "inventory"),
        ("fixed_asset", "AF", "accounting"),
        ("billing_contract", "CT", "sales"),
        ("payment_request", "PDP", "treasury"),
        ("payment_batch", "PB", "treasury"),
        ("staff_advance", "AD", "treasury"),
        ("payroll_run", "FP", "hrm"),
        ("customer", "CL", "codes"),
        ("vendor", "FO", "codes"),
        ("employee", "EMP", "codes"),
        ("product", "P", "codes"),
    ];
}
