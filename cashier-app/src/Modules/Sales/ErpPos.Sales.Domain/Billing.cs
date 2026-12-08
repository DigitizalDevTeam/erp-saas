using ErpPos.SharedKernel;

namespace ErpPos.Sales.Domain;

public enum BillingStatus
{
    Active = 0,
    Paused = 1,
    Ended = 2,
}

/// <summary>
/// Billing contract (erp-saas Billing Contracts, PHASE-06 module 7): lines billed every N months to a customer.
/// The Hub makes an invoice on each due date (catching up missed dates), then moves the next date on; a contract
/// with an end date ends after its last period, and can be renewed by moving the end date.
/// </summary>
public sealed class BillingContract : Entity
{
    private BillingContract()
    {
    }

    public BillingContract(string number, Guid customerId, DateOnly startDate, int intervalMonths)
    {
        Number = number;
        CustomerId = customerId;
        StartDate = startDate;
        IntervalMonths = intervalMonths;
        NextDate = startDate;
    }

    public string Number { get; private set; } = string.Empty;

    public Guid CustomerId { get; set; }

    public string? Title { get; set; }

    public DateOnly StartDate { get; set; }

    /// <summary>1 monthly, 3 quarterly, 6 half-yearly, 12 yearly.</summary>
    public int IntervalMonths { get; set; }

    /// <summary>Date of the next invoice.</summary>
    public DateOnly NextDate { get; set; }

    /// <summary>Last day billed (null = until stopped).</summary>
    public DateOnly? EndDate { get; set; }

    public int DueDays { get; set; } = 30;

    /// <summary>Issue the invoices at once (true) or leave them as drafts to check first.</summary>
    public bool AutoIssue { get; set; } = true;

    public BillingStatus Status { get; set; }

    /// <summary>Raised each time the lines or prices change (erp-saas revisions).</summary>
    public int Revision { get; set; } = 1;

    public string? Note { get; set; }
}

public sealed class BillingContractLine : Entity
{
    private BillingContractLine()
    {
    }

    public BillingContractLine(Guid contractId, string description, decimal qty, decimal unitPrice)
    {
        ContractId = contractId;
        Description = description;
        Qty = qty;
        UnitPrice = unitPrice;
    }

    public Guid ContractId { get; private set; }

    public Guid? ProductId { get; set; }

    public string Description { get; set; } = string.Empty;

    public decimal Qty { get; set; }

    /// <summary>Price with VAT included, like the POS (null product = a service line at this price).</summary>
    public decimal UnitPrice { get; set; }

    /// <summary>VAT of the line (null = the product's taxes; a service line without a product then has none).</summary>
    public Guid? TaxCodeId { get; set; }

    public int Sort { get; set; }
}

/// <summary>One billed period of a contract and the invoice made for it.</summary>
public sealed class BillingOccurrence : Entity
{
    private BillingOccurrence()
    {
    }

    public BillingOccurrence(Guid contractId, DateOnly periodStart, DateOnly periodEnd, Guid documentId, string documentNumber, decimal total)
    {
        ContractId = contractId;
        PeriodStart = periodStart;
        PeriodEnd = periodEnd;
        DocumentId = documentId;
        DocumentNumber = documentNumber;
        Total = total;
    }

    public Guid ContractId { get; private set; }

    public DateOnly PeriodStart { get; private set; }

    public DateOnly PeriodEnd { get; private set; }

    public Guid DocumentId { get; private set; }

    public string DocumentNumber { get; private set; } = string.Empty;

    public decimal Total { get; private set; }
}
