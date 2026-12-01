using ErpPos.SharedKernel;

namespace ErpPos.Accounting.Domain;

/// <summary>
/// Cost centre (erp-saas Cost Centres, PHASE-06 module 14): a part of the business whose income and costs are
/// followed on their own (kitchen, bar, rooms, a shop). A cost centre linked to a branch receives that branch's
/// income and expense lines automatically; a manual journal line can name one; allocations spread shared costs.
/// </summary>
public sealed class CostCentre : Entity
{
    private CostCentre()
    {
    }

    public CostCentre(string code, string name)
    {
        Code = code;
        Name = name;
    }

    public string Code { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public Guid? ParentId { get; set; }

    /// <summary>Income and expense lines of this branch are tagged with this cost centre when they have none.</summary>
    public Guid? BranchId { get; set; }

    /// <summary>Who answers for it (approves its budget when they have the permission).</summary>
    public Guid? ManagerUserId { get; set; }

    public bool IsActive { get; set; } = true;
}

public enum CostBudgetStatus
{
    Draft = 0,
    Submitted = 1,
    Approved = 2,
    Rejected = 3,
}

/// <summary>A cost centre's budget for a year: lines per account and month, submitted and approved.</summary>
public sealed class CostCentreBudget : Entity
{
    private CostCentreBudget()
    {
    }

    public CostCentreBudget(Guid costCentreId, int year)
    {
        CostCentreId = costCentreId;
        Year = year;
    }

    public Guid CostCentreId { get; private set; }

    public int Year { get; private set; }

    public CostBudgetStatus Status { get; set; }

    public Guid? SubmittedBy { get; set; }

    public Guid? DecidedBy { get; set; }

    public DateTime? DecidedAtUtc { get; set; }

    public string? Note { get; set; }
}

public sealed class CostCentreBudgetLine : Entity
{
    private CostCentreBudgetLine()
    {
    }

    public CostCentreBudgetLine(Guid budgetId, Guid accountId, int month, decimal amount)
    {
        BudgetId = budgetId;
        AccountId = accountId;
        Month = month;
        Amount = amount;
    }

    public Guid BudgetId { get; private set; }

    public Guid AccountId { get; private set; }

    public int Month { get; private set; }

    public decimal Amount { get; set; }
}

/// <summary>
/// Allocation template (erp-saas Allocations): the balance of a shared account (rent, power) in a source cost centre
/// — or untagged — is spread to target cost centres by percentage, each month.
/// </summary>
public sealed class AllocationTemplate : Entity
{
    private AllocationTemplate()
    {
    }

    public AllocationTemplate(string name, Guid accountId)
    {
        Name = name;
        AccountId = accountId;
    }

    public string Name { get; set; } = string.Empty;

    public Guid AccountId { get; set; }

    /// <summary>Spread what sits in this cost centre (null = lines of the account without a cost centre).</summary>
    public Guid? SourceCostCentreId { get; set; }

    public bool IsActive { get; set; } = true;
}

public sealed class AllocationTemplateLine : Entity
{
    private AllocationTemplateLine()
    {
    }

    public AllocationTemplateLine(Guid templateId, Guid costCentreId, decimal percent)
    {
        TemplateId = templateId;
        CostCentreId = costCentreId;
        Percent = percent;
    }

    public Guid TemplateId { get; private set; }

    public Guid CostCentreId { get; private set; }

    public decimal Percent { get; set; }
}

/// <summary>One month of one template, posted as one journal.</summary>
public sealed class AllocationRun : Entity
{
    private AllocationRun()
    {
    }

    public AllocationRun(Guid templateId, DateOnly period, decimal amount)
    {
        TemplateId = templateId;
        Period = period;
        Amount = amount;
    }

    public Guid TemplateId { get; private set; }

    public DateOnly Period { get; private set; }

    public decimal Amount { get; private set; }

    public Guid? JournalId { get; set; }
}
