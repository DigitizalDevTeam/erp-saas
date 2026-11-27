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
using ErpPos.Settings.Contracts;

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

    /// <summary>Products below their minimum, with the suggested reorder quantity.</summary>
    public ObservableCollection<LowStockRow> LowStock { get; } = [];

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
        OnPropertyChanged(nameof(CanTransfer));
        OnPropertyChanged(nameof(CanCount));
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
            CountWarehouse = Warehouses.FirstOrDefault(w => w.Id == CountWarehouse?.Id) ?? Warehouses.FirstOrDefault();

            _variants.Clear();
            StockProducts.ReplaceAll((await api.GetAsync<List<ProductSummary>>(InventoryApi.Products).ConfigureAwait(true) ?? []).Where(p => p.TrackStock));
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
            Stock.ReplaceAll(await api.GetAsync<List<StockRow>>(StockApi.Stock + query).ConfigureAwait(true));
            Receipts.ReplaceAll(await api.GetAsync<List<StockDocSummary>>(StockApi.Receipts).ConfigureAwait(true));
            Adjustments.ReplaceAll(await api.GetAsync<List<StockDocSummary>>(StockApi.Adjustments).ConfigureAwait(true));
            Transfers.ReplaceAll(await api.GetAsync<List<TransferSummary>>(TransferApi.Transfers).ConfigureAwait(true));
            Counts.ReplaceAll(await api.GetAsync<List<CountSummary>>(TransferApi.Counts).ConfigureAwait(true));
            LowStock.ReplaceAll(await api.GetAsync<List<LowStockRow>>(StockRuleApi.LowStock + (FilterWarehouse?.Id is { } lw ? $"?warehouseId={lw}" : string.Empty)).ConfigureAwait(true));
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
    private void AddLine() => Lines.Add(new StockLineRow(StockProducts, Units, VariantsOfAsync));

    private readonly Dictionary<Guid, IReadOnlyList<OptionItem>> _variants = [];

    /// <summary>Active variants of a product, asked once per product while the page is open.</summary>
    private async Task<IReadOnlyList<OptionItem>> VariantsOfAsync(Guid productId)
    {
        if (_variants.TryGetValue(productId, out var known))
        {
            return known;
        }

        try
        {
            var c = await api.GetAsync<CompositionDto>(CompositionApi.Composition(productId)).ConfigureAwait(true);
            var list = (c?.Variants ?? []).Where(v => v.IsActive).Select(v => new OptionItem(v.Id, $"{v.Label} ({v.Code})")).ToList();
            _variants[productId] = list;
            return list;
        }
        catch (HttpRequestException)
        {
            return [];
        }
    }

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
                string.IsNullOrWhiteSpace(l.LotNo) ? null : l.LotNo, l.Expiry is { } e ? DateOnly.FromDateTime(e) : null, l.SerialList, l.Variant?.Id))
            .ToList();
        var date = DateOnly.FromDateTime(DocDate.Value);
        try
        {
            InventoryResult? result;
            if (IsTransferForm)
            {
                result = await CreateTransferAsync(warehouse, date, lines).ConfigureAwait(true);
            }
            else if (IsReceiptForm)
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

    // ---- transfers ------------------------------------------------------------------------------

    public ObservableCollection<TransferSummary> Transfers { get; } = [];

    /// <summary>Every active warehouse: a transfer may go to one the user doesn't work with.</summary>
    public ObservableCollection<OptionItem> AllWarehouses { get; } = [];

    public ObservableCollection<ReceiveRow> ReceiveLines { get; } = [];

    public bool CanTransfer => api.PermissionLevel(TransferPermissions.Transfer) != PermissionMode.None;

    public bool IsTransferForm => FormKind == "transfer";

    [ObservableProperty]
    public partial OptionItem? TransferTo { get; set; }

    [ObservableProperty]
    public partial bool SendNow { get; set; } = true;

    [ObservableProperty]
    public partial bool ReceiveNow { get; set; }

    /// <summary>The transfer being received with differences (panel open).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReceiving))]
    public partial TransferSummary? Receiving { get; set; }

    public bool IsReceiving => Receiving is not null;

    partial void OnFormKindChanged(string? value) => OnPropertyChanged(nameof(IsTransferForm));

    [RelayCommand]
    private async Task NewTransferAsync()
    {
        OpenForm("transfer");
        (SendNow, ReceiveNow) = (true, false);
        try
        {
            AllWarehouses.Clear();
            foreach (var w in (await api.GetAsync<List<WarehouseDto>>(InventoryApi.Warehouses).ConfigureAwait(true) ?? []).Where(w => w.IsActive))
            {
                AllWarehouses.Add(new OptionItem(w.Id, w.BranchName is null ? w.Name : $"{w.Name} · {w.BranchName}"));
            }

            TransferTo = AllWarehouses.FirstOrDefault(w => w.Id != DocWarehouse?.Id);
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    private async Task<InventoryResult?> CreateTransferAsync(Guid from, DateOnly date, List<StockDocLine> lines) =>
        TransferTo?.Id is not { } to ? InventoryResult.Fail("transfer.same", string.Empty)
            : await api.SendJsonAsync<InventoryResult>(HttpMethod.Post, TransferApi.Transfers,
                new CreateTransferRequest(from, to, date, DocNote, lines, SendNow || ReceiveNow, ReceiveNow)).ConfigureAwait(true);

    [RelayCommand]
    private Task SendTransferAsync(TransferSummary? t) => t is null ? Task.CompletedTask : TransferActionAsync(TransferApi.Send(t.Id), new { }, "Stock_TransferSent");

    [RelayCommand]
    private Task CancelTransferAsync(TransferSummary? t) => t is null ? Task.CompletedTask : TransferActionAsync(TransferApi.Cancel(t.Id), new { }, "Stock_TransferCancelled");

    /// <summary>Everything arrived as sent.</summary>
    [RelayCommand]
    private Task ReceiveAllAsync(TransferSummary? t) =>
        t is null ? Task.CompletedTask : TransferActionAsync(TransferApi.Receive(t.Id), new ReceiveTransferRequest([]), "Stock_TransferReceived");

    /// <summary>Some goods are missing: open the lines to enter what arrived.</summary>
    [RelayCommand]
    private async Task ReceiveWithDifferencesAsync(TransferSummary? t)
    {
        if (t is null)
        {
            return;
        }

        try
        {
            var detail = await api.GetAsync<TransferDto>(TransferApi.Transfer(t.Id)).ConfigureAwait(true);
            ReceiveLines.Clear();
            foreach (var line in detail?.Lines ?? [])
            {
                ReceiveLines.Add(new ReceiveRow(line));
            }

            Receiving = t;
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private async Task ConfirmReceiveAsync()
    {
        if (Receiving is not { } t)
        {
            return;
        }

        var request = new ReceiveTransferRequest(ReceiveLines.Select(l => new ReceiveLine(l.LineId, (decimal)l.Received, l.MissingSerialList)).ToList());
        await TransferActionAsync(TransferApi.Receive(t.Id), request, "Stock_TransferReceived").ConfigureAwait(true);
        Receiving = null;
    }

    [RelayCommand]
    private void CloseReceive() => Receiving = null;

    private async Task TransferActionAsync(string route, object body, string okKey)
    {
        try
        {
            var result = await api.SendJsonAsync<InventoryResult>(HttpMethod.Post, route, body).ConfigureAwait(true);
            if (result is { Success: true })
            {
                await RefreshAsync().ConfigureAwait(true);
                Show(LocalizationManager.Instance[okKey], error: false);
                return;
            }

            Report(result);
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    // ---- counts ---------------------------------------------------------------------------------

    public ObservableCollection<CountSummary> Counts { get; } = [];

    public ObservableCollection<CountRow> CountLines { get; } = [];

    public bool CanCount => api.PermissionLevel(TransferPermissions.Count) != PermissionMode.None;

    [ObservableProperty]
    public partial OptionItem? CountWarehouse { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOpenCount))]
    public partial CountSummary? OpenCount { get; set; }

    public bool HasOpenCount => OpenCount is not null;

    /// <summary>Only counts still being counted can be edited and posted.</summary>
    public bool OpenCountEditable => OpenCount?.Status == 0;

    partial void OnOpenCountChanged(CountSummary? value) => OnPropertyChanged(nameof(OpenCountEditable));

    [RelayCommand]
    private async Task StartCountAsync()
    {
        var t = LocalizationManager.Instance;
        if ((CountWarehouse ?? Warehouses.FirstOrDefault())?.Id is not { } warehouse)
        {
            return;
        }

        try
        {
            var result = await api.SendJsonAsync<InventoryResult>(HttpMethod.Post, TransferApi.Counts,
                new StartCountRequest(warehouse, DateOnly.FromDateTime(DateTime.Today), null, null)).ConfigureAwait(true);
            if (result is { Success: true, Id: { } id })
            {
                await RefreshAsync().ConfigureAwait(true);
                await OpenCountAsync(Counts.FirstOrDefault(c => c.Id == id)).ConfigureAwait(true);
                Show(t["Stock_CountStarted"], error: false);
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
    private async Task OpenCountAsync(CountSummary? count)
    {
        if (count is null)
        {
            return;
        }

        try
        {
            var detail = await api.GetAsync<CountDto>(TransferApi.Count(count.Id)).ConfigureAwait(true);
            CountLines.Clear();
            foreach (var line in detail?.Lines ?? [])
            {
                CountLines.Add(new CountRow(line));
            }

            OpenCount = detail?.Summary ?? count;
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private async Task SaveCountAsync()
    {
        if (OpenCount is not { } count)
        {
            return;
        }

        var request = new SaveCountRequest(CountLines.Select(l => new CountedQty(l.LineId, l.Counted is { } c ? (decimal)c : null)).ToList());
        try
        {
            var result = await api.SendJsonAsync<InventoryResult>(HttpMethod.Put, TransferApi.CountLines(count.Id), request).ConfigureAwait(true);
            if (result is { Success: true })
            {
                await RefreshAsync().ConfigureAwait(true);
                await OpenCountAsync(Counts.FirstOrDefault(c => c.Id == count.Id)).ConfigureAwait(true);
                Show(LocalizationManager.Instance["Users_Saved"], error: false);
                return;
            }

            Report(result);
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private async Task PostCountAsync()
    {
        var t = LocalizationManager.Instance;
        if (OpenCount is not { } count)
        {
            return;
        }

        await SaveCountAsync().ConfigureAwait(true);
        try
        {
            var route = TransferApi.PostCount(count.Id);
            var (result, needsApproval) = await api.SendActionAsync<InventoryResult>(HttpMethod.Post, route, new { }, null).ConfigureAwait(true);
            if (needsApproval)
            {
                var approval = await approvals.RequestAsync(StockPermissions.Adjust, string.Format(t.Culture, t["Stock_ApproveCount"], count.Number), requireReason: false).ConfigureAwait(true);
                if (approval is null)
                {
                    return;
                }

                (result, _) = await api.SendActionAsync<InventoryResult>(HttpMethod.Post, route, new { }, approval).ConfigureAwait(true);
            }

            if (result is { Success: true })
            {
                OpenCount = null;
                CountLines.Clear();
                await RefreshAsync().ConfigureAwait(true);
                Show(t["Stock_CountPosted"], error: false);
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
    private async Task CancelCountAsync()
    {
        if (OpenCount is not { } count)
        {
            return;
        }

        await TransferActionAsync(TransferApi.CancelCount(count.Id), new { }, "Stock_CountCancelled").ConfigureAwait(true);
        OpenCount = null;
        CountLines.Clear();
    }

    private void Report(InventoryResult? result)
    {
        var t = LocalizationManager.Instance;
        var text = t["Inv_Err_" + (result?.ErrorCode ?? "failed").Replace('.', '_')];

        // Stock errors carry the product and quantities in their message; show that, it is the clearest.
        Show(result?.ErrorMessage is { } m && (text.StartsWith('[') || (result.ErrorCode?.StartsWith("stock.", StringComparison.Ordinal) ?? false)) ? m
            : text.StartsWith('[') ? t["Common_Error"] : text, error: true);
    }

    // ---- prints -------------------------------------------------------------------------------

    /// <summary>The stock list as filtered on screen (warehouse + search).</summary>
    [RelayCommand]
    private Task PrintStockListAsync()
    {
        var query = new List<string>();
        if (FilterWarehouse?.Id is { } w)
        {
            query.Add("warehouseId=" + w);
        }

        if (!string.IsNullOrWhiteSpace(Search))
        {
            query.Add("q=" + Uri.EscapeDataString(Search.Trim()));
        }

        var route = InventoryPrintApi.StockList + (query.Count > 0 ? "?" + string.Join('&', query) : string.Empty);
        return PrintAsync(route, "Print_StockList", PrintSlots.Reports);
    }

    [RelayCommand]
    private Task PrintReceiptAsync(StockDocSummary? doc) =>
        doc is null ? Task.CompletedTask : PrintAsync(InventoryPrintApi.Receipt(doc.Id), "Stock_TabReceipts", PrintSlots.Inventory);

    [RelayCommand]
    private Task PrintAdjustmentAsync(StockDocSummary? doc) =>
        doc is null ? Task.CompletedTask : PrintAsync(InventoryPrintApi.Adjustment(doc.Id), "Stock_TabAdjustments", PrintSlots.Inventory);

    [RelayCommand]
    private Task PrintTransferAsync(TransferSummary? transfer) =>
        transfer is null ? Task.CompletedTask : PrintAsync(InventoryPrintApi.Transfer(transfer.Id), "Stock_TabTransfers", PrintSlots.Inventory);

    /// <summary>The sheet to count with: no system quantities.</summary>
    [RelayCommand]
    private Task PrintCountSheetAsync(CountSummary? count) =>
        count is null ? Task.CompletedTask : PrintAsync(InventoryPrintApi.Count(count.Id, blind: true), "Print_CountSheet", PrintSlots.Inventory);

    [RelayCommand]
    private Task PrintCountResultAsync(CountSummary? count) =>
        count is null ? Task.CompletedTask : PrintAsync(InventoryPrintApi.Count(count.Id, blind: false), "Print_CountResult", PrintSlots.Inventory);

    private async Task PrintAsync(string route, string titleKey, string slot)
    {
        if (await Printing.DocumentPreview.ShowAsync(api, route, titleKey, slot).ConfigureAwait(true) is { } error)
        {
            Show(error, error: true);
        }
    }

    private void Show(string text, bool error)
    {
        Message = text;
        MessageIsError = error;
    }
}

/// <summary>One line of a receipt / adjustment / transfer form.</summary>
/// <param name="variantsOf">Active variants of a product (empty for a product without variants).</param>
public sealed partial class StockLineRow(IReadOnlyList<ProductSummary> products, IReadOnlyList<OptionItem> units,
    Func<Guid, Task<IReadOnlyList<OptionItem>>> variantsOf) : ObservableObject
{
    public IReadOnlyList<ProductSummary> Products { get; } = products;

    public IReadOnlyList<OptionItem> Units { get; } = units;

    /// <summary>The product's variants; a product with variants is stocked per variant, so one must be chosen.</summary>
    public ObservableCollection<OptionItem> Variants { get; } = [];

    [ObservableProperty]
    public partial OptionItem? Variant { get; set; }

    [ObservableProperty]
    public partial bool HasVariants { get; set; }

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
        Variant = null;
        Variants.Clear();
        HasVariants = false;
        if (value is not null)
        {
            Unit = Units.FirstOrDefault(u => u.Id == value.BaseUnitId);
            _ = LoadVariantsAsync(value.Id);
        }
    }

    private async Task LoadVariantsAsync(Guid productId)
    {
        var list = await variantsOf(productId).ConfigureAwait(true);
        if (Product?.Id == productId)
        {
            Variants.ReplaceAll(list);
            HasVariants = Variants.Count > 0;
        }
    }
}

/// <summary>A transfer line on the "receive with differences" panel.</summary>
public sealed partial class ReceiveRow(TransferLineDto line) : ObservableObject
{
    public Guid LineId { get; } = line.Id;

    public string Product { get; } = line.Product;

    public string Unit { get; } = line.Unit;

    public decimal Sent { get; } = line.SentQty;

    public string? LotNo { get; } = line.LotNo;

    public string SerialsSent { get; } = string.Join(", ", line.Serials);

    public bool HasSerials { get; } = line.Serials.Count > 0;

    [ObservableProperty]
    public partial double Received { get; set; } = (double)line.SentQty;

    /// <summary>Serials that did not arrive, separated by commas.</summary>
    [ObservableProperty]
    public partial string? MissingSerials { get; set; }

    public IReadOnlyList<string>? MissingSerialList => string.IsNullOrWhiteSpace(MissingSerials) ? null
        : MissingSerials.Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>A count line: system quantity frozen at the start, counted quantity entered.</summary>
public sealed partial class CountRow(CountLineDto line) : ObservableObject
{
    public Guid LineId { get; } = line.Id;

    public string Product { get; } = line.Variant is null ? $"{line.ProductCode} · {line.Product}" : $"{line.ProductCode} · {line.Product} · {line.Variant}";

    public string Unit { get; } = line.Unit;

    public string? LotNo { get; } = line.LotNo;

    public decimal System { get; } = line.SystemQty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Difference), nameof(HasDifference))]
    public partial double? Counted { get; set; } = (double?)line.CountedQty;

    public decimal? Difference => Counted is { } c ? (decimal)c - System : null;

    public bool HasDifference => Difference is { } d && d != 0;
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
