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

/// <summary>Prep time before sending (erp-saas "Preparation time" modal), split into equal parts, open the drawer.</summary>
public sealed partial class RestaurantViewModel
{
    // ---- preparation time ----------------------------------------------------------------------

    [ObservableProperty]
    public partial bool IsPrepTime { get; set; }

    /// <summary>Minutes until ready for this round (0 = each product's own time). Past it, the kitchen screen shows the line as late.</summary>
    [ObservableProperty]
    public partial double PrepMinutes { get; set; }

    /// <summary>"Send to production": first ask the preparation time, like erp-saas.</summary>
    [RelayCommand]
    private void StartSend()
    {
        if (New.Count == 0)
        {
            return;
        }

        PrepMinutes = 0;
        IsPrepTime = true;
    }

    [RelayCommand]
    private void CancelPrepTime() => IsPrepTime = false;

    [RelayCommand]
    private async Task ConfirmSendAsync()
    {
        IsPrepTime = false;
        await SendAsync().ConfigureAwait(true);
    }

    // ---- split the bill into equal parts -------------------------------------------------------

    [ObservableProperty]
    public partial double SplitParts { get; set; } = 2;

    /// <summary>
    /// Splits every line into N equal parts: N − 1 new checks on this table, the rest stays here
    /// (erp-saas "Split equally"). Each guest then pays their own check.
    /// </summary>
    [RelayCommand]
    private async Task SplitEquallyAsync()
    {
        var parts = (int)Math.Round(SplitParts);
        if (_order is null || parts < 2 || parts > 20)
        {
            Show(LocalizationManager.Instance["Rest_SplitPartsRange"], error: true);
            return;
        }

        var lines = Sent.Where(l => l.Status != 4).Select(l => (l.Id, Share: Math.Round(l.Qty / parts, 3))).Where(x => x.Share > 0).ToList();
        if (lines.Count == 0)
        {
            Show(LocalizationManager.Instance["Rest_SplitNothing"], error: true);
            return;
        }

        IsSplitting = false;
        var id = _order.Summary.Id;
        try
        {
            for (var i = 1; i < parts; i++)
            {
                var r = await api.SendJsonAsync<RestaurantResult>(HttpMethod.Post, RestaurantApi.Split(id),
                    new SplitOrderRequest(lines.Select(x => new SplitLine(x.Id, x.Share)).ToList(), null, null)).ConfigureAwait(true);
                if (r is not { Success: true })
                {
                    Show(ErrorText(r?.ErrorCode, r?.ErrorMessage), error: true);
                    break;
                }
            }

            Show(string.Format(LocalizationManager.Instance.Culture, LocalizationManager.Instance["Rest_SplitEqualDone"], parts), error: false);
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }

        await LoadFloorAsync().ConfigureAwait(true);
        await LoadOrderAsync(id).ConfigureAwait(true);
    }

    // ---- cash drawer ---------------------------------------------------------------------------

    /// <summary>Opens the cash drawer wired to this PC's receipt printer (erp-saas "Open drawer").</summary>
    [RelayCommand]
    private async Task OpenDrawerAsync()
    {
        var error = await printer.OpenDrawerAsync().ConfigureAwait(true);
        Show(error ?? LocalizationManager.Instance["Rest_DrawerOpened"], error: error is not null);
    }
}
