using System.Collections.ObjectModel;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Approvals;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;
using ErpPos.Identity.Contracts;
using ErpPos.Inventory.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>
/// Stock (PRODUCTS-INVENTORY §3): on hand per warehouse with each product's ledger, stock receipts
/// (opening stock / receiving) and adjustments (loss, write-off, correction, internal use).
/// </summary>
public sealed partial class StockViewModel(IdentityApi api, ApprovalPrompt approvals) : ObservableObject, IPageActivated
{
    public ObservableCollection<OptionItem> WarehouseFilter { get; } = [];

    public ObservableCollection<OptionItem> Warehouses { get; } = [];

    public ObservableCollection<StockRow> Stock { get; } = [];

    public ObservableCollection<MovementRow> Ledger { get; } = [];

    public ObservableCollection<StockDocSummary> Receipts { get; } = [];

    public ObservableCollection<StockDocSummary> Adjustments { get; } = [];

    public ObservableCollection<ProductSummary> StockProducts { get; } = [];

    public ObservableCollection<OptionItem> Units { get; } = [];

    public ObservableCollection<StockLineRow> Lines { get; } = [];

    public IReadOnlyList<OptionItem> ReceiptKinds { get; } = [new(null, "ReceiptKind_0", 0), new(null, "ReceiptKind_1", 1)];

    public IReadOnlyList<OptionItem> AdjustmentKinds { get; } =
        [new(null, "AdjustmentKind_0", 0), new(null, "AdjustmentKind_1", 1), new(null, "AdjustmentKind_2", 2), new(null, "AdjustmentKind_3", 3)];

    public bool CanReceive => api.PermissionLevel(StockPermissions.Receive) != PermissionMode.None;

    public bool CanAdjust => api.PermissionLevel(StockPermissions.Adjust) != PermissionMode.None;

    [ObservableProperty]
    public partial OptionItem? FilterWarehouse { get; set; }

    [ObservableProperty]
    public partial string? Search { get; set; }

    [ObservableProperty]
    public partial StockRow? SelectedStock { get; set; }

    [ObservableProperty]
    public partial string? Message { get; set; }

    [ObservableProperty]
    public partial bool MessageIsError { get; set; }

    // ---- document form (receipt or adjustment) --------------------------------------------------

    /// <summary>Which form is open: null none, "receipt" or "adjustment".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReceiptForm), nameof(IsAdjustmentForm), nameof(HasDocForm))]
    public partial string? FormKind { get; set; }

    public bool IsReceiptForm => FormKind == "receipt";

    public bool IsAdjustmentForm => FormKind == "adjustment";

    public bool HasDocForm => FormKind is not null;

    [ObservableProperty]
    public partial OptionItem? DocWarehouse { get; set; }

    [ObservableProperty]
    public partial DateTime? DocDate { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial OptionItem? ReceiptKind { get; set; }

    [ObservableProperty]
    public partial OptionItem? AdjustmentKind { get; set; }

    [ObservableProperty]
    public partial string? DocNote { get; set; }

    [ObservableProperty]
    public partial string? Witness { get; set; }

    public void OnActivated()
    {
        OnPropertyChanged(nameof(CanReceive));
        OnPropertyChanged(nameof(CanAdjust));
        LoadCommand.Execute(null);
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            var mine = await api.GetAsync<List<UserWarehouseDto>>(InventoryApi.MyWarehouses).ConfigureAwait(true) ?? [];
            var keep = FilterWarehouse?.Id;
            WarehouseFilter.Clear();
            WarehouseFilter.Add(new OptionItem(null, "Stock_AllWarehouses"));
            Warehouses.Clear();
            foreach (var w in mine)
            {
                WarehouseFilter.Add(new OptionItem(w.WarehouseId, w.WarehouseName));
                Warehouses.Add(new OptionItem(w.WarehouseId, w.WarehouseName));
            }

            FilterWarehouse = WarehouseFilter.FirstOrDefault(w => w.Id == keep) ?? WarehouseFilter[0];

            StockProducts.Clear();
            (await api.GetAsync<List<ProductSummary>>(InventoryApi.Products).ConfigureAwait(true) ?? [])
                .Where(p => p.TrackStock).ToList().ForEach(StockProducts.Add);
            Units.Clear();
            (await api.GetAsync<List<UnitDto>>(InventoryApi.Units).ConfigureAwait(true) ?? [])
                .Where(u => u.IsActive).ToList().ForEach(u => Units.Add(new OptionItem(u.Id, u.Symbol)));

            await RefreshAsync().ConfigureAwait(true);
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        try
        {
            var query = "?onlyWithStock=true" + (FilterWarehouse?.Id is { } w ? $"&warehouseId={w}" : string.Empty)
                + (string.IsNullOrWhiteSpace(Search) ? string.Empty : "&q=" + Uri.EscapeDataString(Search.Trim()));
            Stock.Clear();
            (await api.GetAsync<List<StockRow>>(StockApi.Stock + query).ConfigureAwait(true) ?? []).ForEach(Stock.Add);
            Receipts.Clear();
            (await api.GetAsync<List<StockDocSummary>>(StockApi.Receipts).ConfigureAwait(true) ?? []).ForEach(Receipts.Add);
            Adjustments.Clear();
            (await api.GetAsync<List<StockDocSummary>>(StockApi.Adjustments).ConfigureAwait(true) ?? []).ForEach(Adjustments.Add);
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    partial void OnFilterWarehouseChanged(OptionItem? value) => RefreshCommand.Execute(null);

    partial void OnSelectedStockChanged(StockRow? value) => _ = LoadLedgerAsync(value);

    private async Task LoadLedgerAsync(StockRow? row)
    {
        Ledger.Clear();
        if (row is null)
        {
            return;
        }

        try
        {
            var rows = await api.GetAsync<List<MovementDto>>($"{StockApi.Movements}?productId={row.ProductId}&warehouseId={row.WarehouseId}").ConfigureAwait(true) ?? [];
            rows.ForEach(m => Ledger.Add(new MovementRow(m)));
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    // ---- forms ----------------------------------------------------------------------------------

    [RelayCommand]
    private void NewReceipt() => OpenForm("receipt");

    [RelayCommand]
    private void NewAdjustment() => OpenForm("adjustment");

    private void OpenForm(string kind)
    {
        FormKind = kind;
        DocWarehouse = Warehouses.FirstOrDefault(w => w.Id == FilterWarehouse?.Id) ?? Warehouses.FirstOrDefault();
        DocDate = DateTime.Today;
        ReceiptKind = ReceiptKinds[1];
        AdjustmentKind = AdjustmentKinds[0];
        (DocNote, Witness) = (null, null);
        Lines.Clear();
        AddLine();
        Message = null;
    }

    [RelayCommand]
    private void CancelForm()
    {
        FormKind = null;
        Lines.Clear();
    }

    [RelayCommand]
    private void AddLine() => Lines.Add(new StockLineRow(StockProducts, Units));

    [RelayCommand]
    private void RemoveLine(StockLineRow? row)
    {
        if (row is not null)
        {
            Lines.Remove(row);
        }
    }

    [RelayCommand]
    private async Task PostAsync()
    {
        var t = LocalizationManager.Instance;
        if (DocWarehouse?.Id is not { } warehouse || DocDate is null)
        {
            Show(t["Inv_Err_document_warehouse"], error: true);
            return;
        }

        var lines = Lines.Where(l => l.Product is not null && l.Qty != 0)
            .Select(l => new StockDocLine(l.Product!.Id, (decimal)l.Qty, l.Unit?.Id ?? l.Product.BaseUnitId, IsReceiptForm ? (decimal?)l.Cost : null,
                string.IsNullOrWhiteSpace(l.LotNo) ? null : l.LotNo, l.Expiry is { } e ? DateOnly.FromDateTime(e) : null, l.SerialList))
            .ToList();
        var date = DateOnly.FromDateTime(DocDate.Value);
        try
        {
            InventoryResult? result;
            if (IsReceiptForm)
            {
                result = await api.SendJsonAsync<InventoryResult>(HttpMethod.Post, StockApi.Receipts,
                    new CreateReceiptRequest(warehouse, date, ReceiptKind?.Value ?? 1, DocNote, lines)).ConfigureAwait(true);
            }
            else
            {
                var request = new CreateAdjustmentRequest(warehouse, date, AdjustmentKind?.Value ?? 0, DocNote ?? string.Empty, Witness, lines);
                var (first, needsApproval) = await api.SendActionAsync<InventoryResult>(HttpMethod.Post, StockApi.Adjustments, request, null).ConfigureAwait(true);
                result = first;
                if (needsApproval)
                {
                    // Cashiers may adjust only with a manager's PIN (LOGIN-POS-SECURITY).
                    var approval = await approvals.RequestAsync(StockPermissions.Adjust, t["Stock_ApproveAdjustment"], requireReason: false).ConfigureAwait(true);
                    if (approval is null)
                    {
                        return;
                    }

                    (result, _) = await api.SendActionAsync<InventoryResult>(HttpMethod.Post, StockApi.Adjustments, request, approval).ConfigureAwait(true);
                }
            }

            if (result is { Success: true })
            {
                FormKind = null;
                Lines.Clear();
                await RefreshAsync().ConfigureAwait(true);
                Show(t["Stock_Posted"], error: false);
                return;
            }

            Report(result);
        }
        catch (HttpRequestException)
        {
            Show(t["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private Task VoidReceiptAsync(StockDocSummary? doc) => VoidAsync(doc, StockApi.Receipts);

    [RelayCommand]
    private Task VoidAdjustmentAsync(StockDocSummary? doc) => VoidAsync(doc, StockApi.Adjustments);

    private async Task VoidAsync(StockDocSummary? doc, string documents)
    {
        if (doc is null || doc.IsVoided)
        {
            return;
        }

        var t = LocalizationManager.Instance;
        try
        {
            var route = StockApi.Void(documents, doc.Id);
            var (result, needsApproval) = await api.SendActionAsync<InventoryResult>(HttpMethod.Post, route, new { }, null).ConfigureAwait(true);
            if (needsApproval)
            {
                var approval = await approvals.RequestAsync(StockPermissions.Adjust, string.Format(t.Culture, t["Stock_ApproveVoid"], doc.Number), requireReason: true, doc.Id, documents).ConfigureAwait(true);
                if (approval is null)
                {
                    return;
                }

                (result, _) = await api.SendActionAsync<InventoryResult>(HttpMethod.Post, route, new { }, approval).ConfigureAwait(true);
            }

            if (result is { Success: true })
            {
                await RefreshAsync().ConfigureAwait(true);
                Show(t["Stock_Voided"], error: false);
                return;
            }

            Report(result);
        }
        catch (HttpRequestException)
        {
            Show(t["Server_Unreachable"], error: true);
        }
    }

    private void Report(InventoryResult? result)
    {
        var t = LocalizationManager.Instance;
        var text = t["Inv_Err_" + (result?.ErrorCode ?? "failed").Replace('.', '_')];

        // Stock errors carry the product and quantities in their message; show that, it is the clearest.
        Show(result?.ErrorMessage is { } m && (text.StartsWith('[') || (result.ErrorCode?.StartsWith("stock.", StringComparison.Ordinal) ?? false)) ? m
            : text.StartsWith('[') ? t["Common_Error"] : text, error: true);
    }

    private void Show(string text, bool error)
    {
        Message = text;
        MessageIsError = error;
    }
}

/// <summary>One line of a receipt / adjustment form.</summary>
public sealed partial class StockLineRow(IReadOnlyList<ProductSummary> products, IReadOnlyList<OptionItem> units) : ObservableObject
{
    public IReadOnlyList<ProductSummary> Products { get; } = products;

    public IReadOnlyList<OptionItem> Units { get; } = units;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLot), nameof(IsSerial))]
    public partial ProductSummary? Product { get; set; }

    [ObservableProperty]
    public partial double Qty { get; set; } = 1;

    [ObservableProperty]
    public partial OptionItem? Unit { get; set; }

    [ObservableProperty]
    public partial double Cost { get; set; }

    [ObservableProperty]
    public partial string? LotNo { get; set; }

    [ObservableProperty]
    public partial DateTime? Expiry { get; set; }

    [ObservableProperty]
    public partial string? Serials { get; set; }

    public bool IsLot => Product?.Tracking == 1;

    public bool IsSerial => Product?.Tracking == 2;

    /// <summary>Serial numbers typed one per line or separated by commas.</summary>
    public IReadOnlyList<string>? SerialList => string.IsNullOrWhiteSpace(Serials) ? null
        : Serials.Split(['\n', '\r', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    partial void OnProductChanged(ProductSummary? value)
    {
        if (value is not null)
        {
            Unit = Units.FirstOrDefault(u => u.Id == value.BaseUnitId);
        }
    }
}

/// <summary>A ledger line with its translated movement type.</summary>
public sealed class MovementRow(MovementDto m)
{
    public string Date { get; } = m.Date.ToString("d", LocalizationManager.Instance.Culture);

    public string Type
    {
        get
        {
            var text = LocalizationManager.Instance["Movement_" + m.Type];
            return (text.StartsWith('[') ? m.Type.ToString(LocalizationManager.Instance.Culture) : text)
                + (m.IsReversal ? " " + LocalizationManager.Instance["Stock_Reversal"] : string.Empty);
        }
    }

    public string? Document { get; } = m.DocumentNumber;

    public string? Detail { get; } = m.LotNo ?? m.Serial;

    public decimal Qty { get; } = m.Qty;

    public decimal UnitCost { get; } = m.UnitCost;

    public decimal Balance { get; } = m.Balance;

    public string? User { get; } = m.User;
}

public partial class StockView
{
    public StockView() => InitializeComponent();
}
