using ErpPos.SharedKernel;

namespace ErpPos.Treasury.Domain;

public enum PaymentRequestStatus
{
    Draft = 0,
    Submitted = 1,
    Approved = 2,
    Rejected = 3,
    Paid = 4,
    Cancelled = 5,
}

/// <summary>
/// A payment someone asks for (erp-saas Payment Requests): submitted, approved by a person with the approval
/// permission, then paid alone or in a payment batch. Paying it is an ordinary treasury payment.
/// </summary>
public sealed class PaymentRequest : Entity
{
    private PaymentRequest()
    {
    }

    public PaymentRequest(string number, DateOnly date, string payee, decimal amount)
    {
        Number = number;
        Date = date;
        Payee = payee;
        Amount = amount;
    }

    public string Number { get; private set; } = string.Empty;

    public DateOnly Date { get; set; }

    /// <summary>Wanted by (forecast and batches use it).</summary>
    public DateOnly? DueDate { get; set; }

    public string Payee { get; set; } = string.Empty;

    public string? Category { get; set; }

    /// <summary>Cost centre the expense belongs to (carried onto the payment).</summary>
    public Guid? CostCentreId { get; set; }

    public decimal Amount { get; set; }

    public string? Reason { get; set; }

    /// <summary>Proposed account to pay from.</summary>
    public Guid? AccountId { get; set; }

    public PaymentRequestStatus Status { get; set; }

    public Guid? RequestedBy { get; set; }

    public Guid? DecidedBy { get; set; }

    public DateTime? DecidedAtUtc { get; set; }

    public string? DecisionNote { get; set; }

    public Guid? BatchId { get; set; }

    /// <summary>The treasury payment that paid it.</summary>
    public Guid? MovementId { get; set; }
}

public enum PaymentBatchStatus
{
    Draft = 0,
    Approved = 1,
    Paid = 2,
    Cancelled = 3,
}

/// <summary>Several approved requests paid together from one account (erp-saas Payment Batches).</summary>
public sealed class PaymentBatch : Entity
{
    private PaymentBatch()
    {
    }

    public PaymentBatch(string number, DateOnly date, Guid accountId)
    {
        Number = number;
        Date = date;
        AccountId = accountId;
    }

    public string Number { get; private set; } = string.Empty;

    public DateOnly Date { get; set; }

    public Guid AccountId { get; set; }

    public PaymentBatchStatus Status { get; set; }

    public decimal Total { get; set; }

    public string? Note { get; set; }

    public Guid? ApprovedBy { get; set; }

    public DateTime? ApprovedAtUtc { get; set; }

    public DateTime? PaidAtUtc { get; set; }
}

public enum StaffAdvanceStatus
{
    Open = 0,
    Settled = 1,
}

/// <summary>
/// Money advanced to an employee (erp-saas Advances): paid from an account into the staff advances account, then
/// settled by expenses justified (booked as expenses) and / or the unused cash given back.
/// </summary>
public sealed class StaffAdvance : Entity
{
    private StaffAdvance()
    {
    }

    public StaffAdvance(string number, DateOnly date, string person, decimal amount, Guid accountId)
    {
        Number = number;
        Date = date;
        Person = person;
        Amount = amount;
        AccountId = accountId;
    }

    public string Number { get; private set; } = string.Empty;

    public DateOnly Date { get; private set; }

    /// <summary>HRM employee, when the person is one.</summary>
    public Guid? EmployeeId { get; set; }

    public string Person { get; set; } = string.Empty;

    public string? Purpose { get; set; }

    public decimal Amount { get; private set; }

    public Guid AccountId { get; private set; }

    public decimal Justified { get; set; }

    public decimal Returned { get; set; }

    public StaffAdvanceStatus Status { get; set; }

    public decimal Outstanding => Amount - Justified - Returned;
}

/// <summary>Expenses justified against an advance: Dr other expenses / Cr staff advances (posted by the accounting hook).</summary>
public sealed class AdvanceSettlement : Entity
{
    private AdvanceSettlement()
    {
    }

    public AdvanceSettlement(Guid advanceId, DateOnly date, decimal expenses, decimal returned)
    {
        AdvanceId = advanceId;
        Date = date;
        Expenses = expenses;
        Returned = returned;
    }

    public Guid AdvanceId { get; private set; }

    public DateOnly Date { get; private set; }

    public decimal Expenses { get; private set; }

    public decimal Returned { get; private set; }

    public string? Note { get; set; }
}
