using ErpPos.Desktop.Approvals;
using ErpPos.Desktop.Localization;
using ErpPos.Inventory.Contracts;
using ErpPos.Sales.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>
/// Adding a product the active warehouse can't cover, as ERP SaaS (ProductServiceController::negativeStockGate):
/// a product allowed to go negative passes; a batch / serial product is refused ("out of stock"); a user who may
/// authorise it passes; anyone else needs a manager now. The approval then goes with the sale / kitchen order.
/// </summary>
public static class PosStockGate
{
    public enum Outcome
    {
        Proceed,
        OutOfStock,
        Cancelled,
    }

    public static async Task<(Outcome Outcome, ApprovalRef? Approval)> CheckAsync(ApprovalPrompt approvals, PosProductDto product,
        WarehouseAvailability? at, decimal requested)
    {
        ArgumentNullException.ThrowIfNull(approvals);
        ArgumentNullException.ThrowIfNull(product);
        if (at is null || at.Sufficient || product.AllowNegative)
        {
            return (Outcome.Proceed, null);
        }

        if (product.NeverNegative)
        {
            return (Outcome.OutOfStock, null);
        }

        var t = LocalizationManager.Instance;
        var text = string.Format(t.Culture, t["Pos_BelowZero"], product.Name,
            (at.SellableQty ?? 0).ToString("0.###", t.Culture), requested.ToString("0.###", t.Culture));
        var approval = await approvals.RequestAsync(SalesPermissions.NegativeStock, text, requireReason: false).ConfigureAwait(true);
        return approval is null
            ? (Outcome.Cancelled, null)
            : (Outcome.Proceed, new ApprovalRef(SalesPermissions.NegativeStock, approval.Value == Guid.Empty ? Guid.NewGuid() : approval.Value));
    }
}
