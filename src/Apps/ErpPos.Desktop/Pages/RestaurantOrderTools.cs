using System.Collections.ObjectModel;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Sales.Contracts;
using ErpPos.Settings.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>
/// The erp-saas restaurant order panel tools: discount (fixed / %), sub-total / discount / total,
/// empty the unsent lines, re-print the kitchen slip, and at payment the document type, the customer and the invoice.
/// </summary>
public sealed partial class RestaurantViewModel
{
    // ---- discount and totals -------------------------------------------------------------------

    /// <summary>Discount as a percentage (true) or a fixed amount (false), like erp-saas.</summary>
    [ObservableProperty]
    public partial bool DiscountIsPercent { get; set; }

    [ObservableProperty]
    public partial double DiscountValue { get; set; }

    [ObservableProperty]
    public partial string SubtotalText { get; set; } = "0.00";

    [ObservableProperty]
    public partial string DiscountText { get; set; } = "0.00";

    partial void OnDiscountIsPercentChanged(bool value) => Recalc();

    partial void OnDiscountValueChanged(double value) => Recalc();

    /// <summary>Lines still on the bill: sent (not voided) and not sent yet.</summary>
    private decimal OrderSubtotal => (_order?.Lines.Where(l => l.Status != 4).Sum(l => l.Total) ?? 0) + New.Sum(n => n.Amount);

    /// <summary>The discount in money, never more than the bill.</summary>
    private decimal DiscountAmount(decimal subtotal)
    {
        var value = (decimal)Math.Max(0, DiscountValue);
        var amount = DiscountIsPercent ? Math.Round(subtotal * Math.Min(value, 100) / 100, 2) : value;
        return Math.Min(amount, subtotal);
    }

    // ---- order panel tools ---------------------------------------------------------------------

    /// <summary>Removes the lines not sent to the kitchen yet (erp-saas "Empty cart").</summary>
    [RelayCommand]
    private void EmptyNew()
    {
        New.Clear();
        Recalc();
    }

    /// <summary>Re-prints the kitchen / bar slip of the last round sent (erp-saas "Print kitchen slip").</summary>
    [RelayCommand]
    private async Task KitchenSlipAsync()
    {
        if (_order is null || _order.Lines.Count == 0)
        {
            Show(LocalizationManager.Instance["Rest_NothingSent"], error: true);
            return;
        }

        var round = _order.Lines.Max(l => l.Round);
        var zones = _order.Lines.Where(l => l.Round == round && l.Zone > 0).Select(l => l.Zone).Distinct().ToList();
        await PrintTicketsAsync(_order.Summary.Id, round, zones).ConfigureAwait(true);
    }

    // ---- payment: document type, customer, invoice ---------------------------------------------

    public IReadOnlyList<OptionItem> DocumentTypes { get; } =
        [new(null, "PosDoc_0", 0), new(null, "PosDoc_1", 1), new(null, "PosDoc_2", 2)];

    public ObservableCollection<CustomerDto> Customers { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsPayment))]
    public partial OptionItem? PayDocumentType { get; set; }

    [ObservableProperty]
    public partial CustomerDto? PayCustomer { get; set; }

    /// <summary>Print an invoice (FR for a cash sale, FT for a credit sale) after paying.</summary>
    [ObservableProperty]
    public partial bool IssueInvoice { get; set; }

    /// <summary>A cash sale is paid now; a credit sale goes on the customer's account; internal use has no payment.</summary>
    public bool NeedsPayment => (PayDocumentType?.Value ?? 0) == 0;

    partial void OnPayDocumentTypeChanged(OptionItem? value) => UpdateDue();

    private async Task LoadPayChoicesAsync()
    {
        PayDocumentType = DocumentTypes[0];
        IssueInvoice = false;
        try
        {
            var keep = PayCustomer?.Id;
            Customers.ReplaceAll((await api.GetAsync<List<CustomerDto>>(SalesApi.Customers).ConfigureAwait(true) ?? []).Where(c => c.IsActive));
            PayCustomer = Customers.FirstOrDefault(c => c.Id == keep) ?? Customers.FirstOrDefault(c => c.IsWalkIn);
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    /// <summary>Invoice for the sale just paid, shown for printing.</summary>
    private async Task IssueInvoiceAsync(Guid saleId)
    {
        try
        {
            var customer = PayCustomer is { IsWalkIn: false } c ? c.Id : (Guid?)null;
            var r = await api.SendJsonAsync<InvoiceResult>(HttpMethod.Post, InvoiceApi.FromSale(saleId), new IssueInvoiceRequest(customer)).ConfigureAwait(true);
            if (r is not { Success: true, Id: { } id })
            {
                Show(r?.ErrorMessage ?? LocalizationManager.Instance["Common_Error"], error: true);
                return;
            }

            if (await Printing.DocumentPreview.ShowAsync(api, InvoiceApi.Print(id), "Inv_Title", PrintSlots.Sales).ConfigureAwait(true) is { } error)
            {
                Show(error, error: true);
            }
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }
}
