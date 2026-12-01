using ErpPos.SharedKernel;

namespace ErpPos.Accounting.Domain;

/// <summary>Asset category (erp-saas Fixed Assets → Categories): its accounts and default useful life.</summary>
public sealed class AssetCategory : Entity
{
    private AssetCategory()
    {
    }

    public AssetCategory(string code, string name, Guid assetAccountId, Guid accumulatedAccountId, Guid depreciationAccountId, int lifeMonths)
    {
        Code = code;
        Name = name;
        AssetAccountId = assetAccountId;
        AccumulatedAccountId = accumulatedAccountId;
        DepreciationAccountId = depreciationAccountId;
        LifeMonths = lifeMonths;
    }

    public string Code { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    /// <summary>Class 32: the asset at cost.</summary>
    public Guid AssetAccountId { get; set; }

    /// <summary>Class 38: accumulated depreciation (credit balance).</summary>
    public Guid AccumulatedAccountId { get; set; }

    /// <summary>Class 66: depreciation of the period.</summary>
    public Guid DepreciationAccountId { get; set; }

    public int LifeMonths { get; set; }

    /// <summary>Value left at the end of the life, % of cost (not depreciated).</summary>
    public decimal ResidualPct { get; set; }

    public bool IsActive { get; set; } = true;
}

/// <summary>Where assets are (a room, a branch, a vehicle park).</summary>
public sealed class AssetLocation : Entity
{
    private AssetLocation()
    {
    }

    public AssetLocation(string name) => Name = name;

    public string Name { get; set; } = string.Empty;

    public Guid? BranchId { get; set; }

    public bool IsActive { get; set; } = true;
}

public enum AssetStatus
{
    Draft = 0,
    Active = 1,
    Disposed = 2,
}

/// <summary>
/// A fixed asset (erp-saas Asset Register). Acquired at cost, depreciated straight-line by month from the month
/// after acquisition over its life down to its residual value, then disposed (sold or written off).
/// </summary>
public sealed class FixedAsset : Entity
{
    private FixedAsset()
    {
    }

    public FixedAsset(string number, string name, Guid categoryId)
    {
        Number = number;
        Name = name;
        CategoryId = categoryId;
    }

    public string Number { get; private set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public Guid CategoryId { get; set; }

    public string? SerialNo { get; set; }

    public Guid? LocationId { get; set; }

    /// <summary>Employee it is assigned to (HRM employee id).</summary>
    public Guid? EmployeeId { get; set; }

    public Guid? BranchId { get; set; }

    public DateOnly AcquiredOn { get; set; }

    public decimal Cost { get; set; }

    public decimal ResidualValue { get; set; }

    public int LifeMonths { get; set; }

    /// <summary>First month depreciated (the month after acquisition).</summary>
    public DateOnly DepreciationStart { get; set; }

    /// <summary>Depreciation posted so far (sum of the depreciation lines).</summary>
    public decimal Accumulated { get; set; }

    public AssetStatus Status { get; set; }

    /// <summary>What the acquisition was credited to (supplier of fixed assets, bank…).</summary>
    public Guid? CreditAccountId { get; set; }

    public Guid? AcquisitionJournalId { get; set; }

    public DateOnly? DisposedOn { get; set; }

    public decimal DisposalAmount { get; set; }

    public Guid? DisposalJournalId { get; set; }

    public string? Note { get; set; }

    /// <summary>Depreciation already done before the asset came into ERPPOS (an imported asset); its life is then the months left.</summary>
    public decimal OpeningAccumulated { get; set; }

    public decimal BookValue => Cost - Accumulated;

    public decimal MonthlyDepreciation => LifeMonths <= 0 ? 0 : Math.Round((Cost - ResidualValue - OpeningAccumulated) / LifeMonths, 2);
}

/// <summary>One month of depreciation of one asset, posted by a run.</summary>
public sealed class AssetDepreciation : Entity
{
    private AssetDepreciation()
    {
    }

    public AssetDepreciation(Guid assetId, Guid runId, DateOnly period, decimal amount)
    {
        AssetId = assetId;
        RunId = runId;
        Period = period;
        Amount = amount;
    }

    public Guid AssetId { get; private set; }

    public Guid RunId { get; private set; }

    /// <summary>First day of the month depreciated.</summary>
    public DateOnly Period { get; private set; }

    public decimal Amount { get; private set; }
}

/// <summary>A monthly depreciation run: one journal for all assets of the month.</summary>
public sealed class DepreciationRun : Entity
{
    private DepreciationRun()
    {
    }

    public DepreciationRun(DateOnly period) => Period = period;

    public DateOnly Period { get; private set; }

    public decimal Total { get; set; }

    public int AssetCount { get; set; }

    public Guid? JournalId { get; set; }
}

public enum AssetEventKind
{
    /// <summary>Moved to another location and / or assigned to an employee.</summary>
    Transfer = 0,
    Maintenance = 1,

    /// <summary>Physical verification: the asset was seen where it should be.</summary>
    Verification = 2,
}

/// <summary>History of an asset: transfers / assignments, maintenance, physical verification.</summary>
public sealed class AssetEvent : Entity
{
    private AssetEvent()
    {
    }

    public AssetEvent(Guid assetId, DateOnly date, AssetEventKind kind)
    {
        AssetId = assetId;
        Date = date;
        Kind = kind;
    }

    public Guid AssetId { get; private set; }

    public DateOnly Date { get; private set; }

    public AssetEventKind Kind { get; private set; }

    public Guid? LocationId { get; set; }

    public Guid? EmployeeId { get; set; }

    public decimal Cost { get; set; }

    public string? Note { get; set; }
}
