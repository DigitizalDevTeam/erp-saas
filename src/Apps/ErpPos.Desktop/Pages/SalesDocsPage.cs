using System.Collections.ObjectModel;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;
using ErpPos.Identity.Contracts;
using ErpPos.Inventory.Contracts;
using ErpPos.Sales.Contracts;
using ErpPos.Settings.Contracts;
using ErpPos.Treasury.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>
/// Sales documents (Phase 3 part 4): every type in one list with an editor (draft → issue → convert →
/// void / print), customer receipts, and customer statements with print.
/// </summary>
public sealed partial class SalesDocsViewModel(IdentityApi api) : ObservableObject, IPageActivated
{
    private static LocalizationManager T => LocalizationManager.Instance;

    private static readonly Dictionary<int, int[]> NextTypes = new() { [0] = [1, 2, 3, 4], [1] = [3], [2] = [1, 3], [3] = [4, 5], [4] = [3] };

    public IReadOnlyList<OptionItem> Types { get; } = Enumerable.Range(0, 6).Select(i => new OptionItem(null, "SalDoc_" + i, i)).ToList();

    public IReadOnlyList<OptionItem> TypeFilters { get; } = [new(null, "Acc_SourceAll", -1), .. Enumerable.Range(0, 6).Select(i => new OptionItem(null, "SalDoc_" + i, i))];

    public ObservableCollection<OptionItem> CustomerOptions { get; } = [];

    public ObservableCollection<OptionItem> WarehouseOptions { get; } = [];

    public ObservableCollection<OptionItem> UnitOptions { get; } = [];

    public ObservableCollection<OptionItem> ProductOptions { get; } = [];

    public ObservableCollection<OptionItem> TaxOptions { get; } = [];

    public ObservableCollection<OptionItem> MoneyAccounts { get; } = [];

    private Dictionary<Guid, ProductSummary> _products = [];

    public bool CanManage => api.PermissionLevel(SalesDocPermissions.Manage) != PermissionMode.None;

    public bool CanReceive => api.PermissionLevel(SalesDocPermissions.Receive) != PermissionMode.None;

    [ObservableProperty]
    public partial string? Message { get; set; }

    [ObservableProperty]
    public partial bool MessageIsError { get; set; }

    public void OnActivated()
    {
        OnPropertyChanged(nameof(CanManage));
        OnPropertyChanged(nameof(CanReceive));
        LoadCommand.Execute(null);
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            CustomerOptions.ReplaceAll((await api.GetAsync<List<IdName>>(SalesApi.Customers).ConfigureAwait(true) ?? []).Select(c => new OptionItem(c.Id, c.Name)));
            WarehouseOptions.ReplaceAll((await api.GetAsync<List<IdName>>(InventoryApi.Warehouses).ConfigureAwait(true) ?? []).Select(w => new OptionItem(w.Id, w.Name)));
            UnitOptions.ReplaceAll((await api.GetAsync<List<UnitDto>>(InventoryApi.Units).ConfigureAwait(true) ?? []).Where(u => u.IsActive).Select(u => new OptionItem(u.Id, u.Symbol)));
            var products = await api.GetAsync<List<ProductSummary>>(InventoryApi.Products).ConfigureAwait(true) ?? [];
            _products = products.ToDictionary(p => p.Id);
            ProductOptions.ReplaceAll([new OptionItem(null, "Pur_FreeText"), .. products.Select(p => new OptionItem(p.Id, $"{p.Code} · {p.Name}"))]);
            TaxOptions.ReplaceAll([new OptionItem(null, "Sal_ProductTax"), .. (await api.GetAsync<List<TaxDto>>(SettingsApi.Taxes).ConfigureAwait(true) ?? []).Where(t => t.IsActive)
                .Select(t => new OptionItem(t.Id, $"{t.Code} ({t.RatePercent:0.##}%)"))]);
            if (CanReceive)
            {
                MoneyAccounts.ReplaceAll((await api.GetAsync<List<MoneyAccountDto>>(TreasuryApi.Accounts).ConfigureAwait(true) ?? []).Where(a => a.Kind != 3)
                    .Select(a => new OptionItem(a.Id, $"{a.Code} · {a.Name}")));
                ReceiveAccount ??= MoneyAccounts.FirstOrDefault();
                await LoadReceiptsAsync().ConfigureAwait(true);
            }

            FilterType ??= TypeFilters[0];
            await LoadDocumentsAsync().ConfigureAwait(true);
            await LoadTargetsAsync().ConfigureAwait(true);
            if (EditLines.Count == 0)
            {
                NewDocument();
            }
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    // ---- list --------------------------------------------------------------------------------

    public ObservableCollection<SalesDocRow> Documents { get; } = [];

    [ObservableProperty]
    public partial OptionItem? FilterType { get; set; }

    [ObservableProperty]
    public partial DateTime From { get; set; } = DateTime.Today.AddDays(-90);

    [ObservableProperty]
    public partial DateTime To { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial string? Search { get; set; }

    [ObservableProperty]
    public partial SalesDocRow? SelectedDocument { get; set; }

    [RelayCommand]
    private async Task LoadDocumentsAsync()
    {
        var type = FilterType is { Value: >= 0 } f ? $"&type={f.Value}" : string.Empty;
        var q = string.IsNullOrWhiteSpace(Search) ? string.Empty : "&q=" + Uri.EscapeDataString(Search.Trim());
        var list = await api.GetAsync<List<SalesDocSummaryDto>>($"{SalesDocApi.Documents}?from={From:yyyy-MM-dd}&to={To:yyyy-MM-dd}{type}{q}").ConfigureAwait(true) ?? [];
        Documents.ReplaceAll(list.Select(d => new SalesDocRow(d, T)));
    }

    partial void OnSelectedDocumentChanged(SalesDocRow? value)
    {
        if (value is not null)
        {
            _ = OpenAsync(value.Id);
        }
    }

    // ---- editor ------------------------------------------------------------------------------

    public ObservableCollection<SalesEditLine> EditLines { get; } = [];

    public ObservableCollection<OptionItem> ConvertTargets { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDraft), nameof(IsIssued), nameof(EditTitle), nameof(IsNew))]
    public partial SalesDocDto? Current { get; set; }

    public bool IsNew => Current is null;

    public bool IsDraft => Current is null || Current.Summary.Status == 0;

    public bool IsIssued => Current is { Summary.Status: 1 or 2 };

    public string EditTitle => Current is null
        ? T["Pur_New"]
        : $"{T["SalDoc_" + Current.Summary.Type]} {(Current.Summary.Number.Length == 0 ? T["Pur_Draft"] : Current.Summary.Number)} · {T["PurStatus_" + Current.Summary.Status]}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanMoveStock), nameof(MovesStockLabel))]
    public partial OptionItem? EditType { get; set; }

    /// <summary>Invoice (deliver now) and credit note (goods come back) can move stock; a delivery note always does.</summary>
    public bool CanMoveStock => EditType?.Value is 3 or 4 or 5;

    public string MovesStockLabel => T[EditType?.Value == 5 ? "Sal_GoodsBack" : "Sal_DeliverNow"];

    [ObservableProperty]
    public partial OptionItem? EditCustomer { get; set; }

    [ObservableProperty]
    public partial DateTime EditDate { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial DateTime? EditDueDate { get; set; }

    [ObservableProperty]
    public partial OptionItem? EditWarehouse { get; set; }

    [ObservableProperty]
    public partial bool EditMovesStock { get; set; } = true;

    [ObservableProperty]
    public partial string? EditReference { get; set; }

    [ObservableProperty]
    public partial string? EditNote { get; set; }

    [ObservableProperty]
    public partial string? EditTotals { get; set; }

    [ObservableProperty]
    public partial OptionItem? ConvertTo { get; set; }

    [ObservableProperty]
    public partial string? VoidReason { get; set; }

    [RelayCommand]
    private void NewDocument()
    {
        Current = null;
        (EditType, EditCustomer, EditDate, EditDueDate, EditReference, EditNote, EditMovesStock) = (Types[3], CustomerOptions.FirstOrDefault(), DateTime.Today, null, null, null, true);
        EditWarehouse = WarehouseOptions.FirstOrDefault();
        EditLines.Clear();
        AddLine();
        ConvertTargets.Clear();
        UpdateTotals();
    }

    private async Task OpenAsync(Guid id)
    {
        var d = await api.GetAsync<SalesDocDto>(SalesDocApi.Document(id)).ConfigureAwait(true);
        if (d is null)
        {
            return;
        }

        Current = d;
        EditType = Types[d.Summary.Type];
        EditCustomer = CustomerOptions.FirstOrDefault(c => c.Id == d.Summary.CustomerId) ?? new OptionItem(d.Summary.CustomerId, d.Summary.Customer);
        (EditDate, EditDueDate, EditReference, EditNote, EditMovesStock) = (d.Summary.Date.ToDateTime(TimeOnly.MinValue), d.Summary.DueDate?.ToDateTime(TimeOnly.MinValue),
            d.Summary.CustomerReference, d.Note, d.MovesStock);
        EditWarehouse = WarehouseOptions.FirstOrDefault(w => w.Id == d.WarehouseId) ?? WarehouseOptions.FirstOrDefault();
        EditLines.Clear();
        foreach (var l in d.Lines)
        {
            var line = NewLine();
            line.Product = ProductOptions.FirstOrDefault(p => p.Id == l.ProductId) ?? ProductOptions[0];
            (line.Description, line.Qty, line.UnitPrice, line.IncludesTax, line.Discount, line.SourceLineId) =
                (l.Description, (double)l.Qty, (double)l.UnitPrice, l.PriceIncludesTax, (double)l.Discount, l.SourceLineId);
            line.Unit = UnitOptions.FirstOrDefault(u => u.Id == l.UnitId);
            line.Tax = TaxOptions.FirstOrDefault(t => l.TaxCodeIds.Count > 0 && t.Id == l.TaxCodeIds[0]) ?? TaxOptions[0];
            line.TaxCodes = l.TaxCodeIds;
            EditLines.Add(line);
        }

        ConvertTargets.ReplaceAll(NextTypes.GetValueOrDefault(d.Summary.Type, []).Where(t => !(d.Summary.Type == 3 && t == 4 && d.MovesStock)).Select(t => Types[t]));
        ConvertTo = ConvertTargets.FirstOrDefault();
        UpdateTotals();
    }

    private SalesEditLine NewLine()
    {
        var line = new SalesEditLine(ProductOptions, UnitOptions, TaxOptions);
        line.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SalesEditLine.Product) && line.Product?.Id is { } pid && _products.TryGetValue(pid, out var p))
            {
                line.Description ??= p.Name;
                line.Unit ??= UnitOptions.FirstOrDefault(u => u.Text == p.BaseUnit);
                if (line.UnitPrice == 0)
                {
                    line.UnitPrice = (double)p.SalePrice;
                }
            }

            UpdateTotals();
        };
        return line;
    }

    [RelayCommand]
    private void AddLine() => EditLines.Add(NewLine());

    [RelayCommand]
    private void RemoveLine(SalesEditLine? line)
    {
        if (line is not null && EditLines.Count > 1)
        {
            EditLines.Remove(line);
            UpdateTotals();
        }
    }

    private void UpdateTotals()
    {
        var gross = EditLines.Sum(l => Math.Round((decimal)l.Qty * (decimal)l.UnitPrice - (decimal)l.Discount, 2));
        EditTotals = Current is { } c && c.Summary.Status != 0
            ? string.Format(T.Culture, T["Pur_Totals"], PosViewModel.Money(c.NetTotal), PosViewModel.Money(c.TaxTotal), PosViewModel.Money(c.Summary.Total))
            : string.Format(T.Culture, T["Sal_Lines"], PosViewModel.Money(gross));
    }

    private SaveSalesDocumentRequest Request() => new(EditType?.Value ?? 3, EditCustomer?.Id ?? Guid.Empty, DateOnly.FromDateTime(EditDate),
        EditDueDate is { } due ? DateOnly.FromDateTime(due) : null, EditWarehouse?.Id, EditReference, EditNote, EditMovesStock,
        EditLines.Where(l => l.Qty > 0).Select(l => new SalesLineRequest(l.Product?.Id, null, l.Description, (decimal)l.Qty, l.Unit?.Id, (decimal)l.UnitPrice,
            l.IncludesTax, (decimal)l.Discount, l.Tax?.Id is { } tax ? [tax] : l.TaxCodes.Count > 0 ? l.TaxCodes : null, l.SourceLineId)).ToList(),
        Current?.Summary.SourceDocumentId);

    [RelayCommand]
    private async Task SaveDraftAsync()
    {
        var id = Current?.Summary.Id;
        if (await SendAsync(id is null ? HttpMethod.Post : HttpMethod.Put, id is null ? SalesDocApi.Documents : SalesDocApi.Document(id.Value), Request()).ConfigureAwait(true)
            is { Id: { } docId })
        {
            await LoadDocumentsAsync().ConfigureAwait(true);
            await OpenAsync(docId).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task IssueAsync()
    {
        var id = Current?.Summary.Id;
        var saved = await SendAsync(id is null ? HttpMethod.Post : HttpMethod.Put, id is null ? SalesDocApi.Documents : SalesDocApi.Document(id.Value), Request())
            .ConfigureAwait(true);
        if (saved?.Id is { } docId && await SendAsync(HttpMethod.Post, SalesDocApi.Issue(docId), new { }).ConfigureAwait(true) is not null)
        {
            await LoadDocumentsAsync().ConfigureAwait(true);
            await OpenAsync(docId).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task ConvertAsync()
    {
        if (Current is not null && ConvertTo is not null
            && await SendAsync(HttpMethod.Post, SalesDocApi.Convert(Current.Summary.Id), new ConvertSalesRequest(ConvertTo.Value)).ConfigureAwait(true) is { Id: { } id })
        {
            await LoadDocumentsAsync().ConfigureAwait(true);
            await OpenAsync(id).ConfigureAwait(true);
            Show(T["Pur_Converted"], error: false);
        }
    }

    [RelayCommand]
    private async Task VoidAsync()
    {
        if (Current is null)
        {
            return;
        }

        var wasDraft = Current.Summary.Status == 0;
        if (await SendAsync(HttpMethod.Post, SalesDocApi.Void(Current.Summary.Id), new VoidSalesRequest(VoidReason ?? string.Empty)).ConfigureAwait(true) is not null)
        {
            VoidReason = null;
            await LoadDocumentsAsync().ConfigureAwait(true);
            if (wasDraft)
            {
                NewDocument();
            }
            else
            {
                await OpenAsync(Current.Summary.Id).ConfigureAwait(true);
            }
        }
    }

    [RelayCommand]
    private async Task PrintAsync()
    {
        if (Current is not null && await Printing.DocumentPreview.ShowAsync(api, SalesDocApi.Print(Current.Summary.Id), "SalDoc_" + Current.Summary.Type, PrintSlots.Sales)
                .ConfigureAwait(true) is { } error)
        {
            Show(error, error: true);
        }
    }

    // ---- receipts ----------------------------------------------------------------------------

    public ObservableCollection<CustomerReceiptDto> Receipts { get; } = [];

    public ObservableCollection<SalesDocRow> OpenInvoices { get; } = [];

    [ObservableProperty]
    public partial OptionItem? ReceiveCustomer { get; set; }

    [ObservableProperty]
    public partial OptionItem? ReceiveAccount { get; set; }

    [ObservableProperty]
    public partial double ReceiveAmount { get; set; }

    [ObservableProperty]
    public partial DateTime ReceiveDate { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial string? ReceiveReference { get; set; }

    partial void OnReceiveCustomerChanged(OptionItem? value) => _ = LoadOpenInvoicesAsync();

    private async Task LoadOpenInvoicesAsync()
    {
        if (ReceiveCustomer?.Id is not { } customer)
        {
            OpenInvoices.Clear();
            return;
        }

        var invoices = await api.GetAsync<List<SalesDocSummaryDto>>($"{SalesDocApi.Documents}?type=3&status=1&customerId={customer}&from=2000-01-01&to={DateTime.Today:yyyy-MM-dd}")
            .ConfigureAwait(true) ?? [];
        OpenInvoices.ReplaceAll(invoices.OrderBy(i => i.DueDate ?? i.Date).Select(i => new SalesDocRow(i, T)));
        ReceiveAmount = (double)invoices.Sum(i => i.Outstanding);
    }

    private async Task LoadReceiptsAsync() => Receipts.ReplaceAll(await api.GetAsync<List<CustomerReceiptDto>>(SalesDocApi.Receipts).ConfigureAwait(true) ?? []);

    [RelayCommand]
    private async Task ReceiveAsync()
    {
        if (ReceiveCustomer?.Id is not { } customer || ReceiveAccount?.Id is not { } account)
        {
            return;
        }

        if (await SendAsync(HttpMethod.Post, SalesDocApi.Receipts, new CreateCustomerReceiptRequest(customer, account, DateOnly.FromDateTime(ReceiveDate), (decimal)ReceiveAmount,
                ReceiveReference, null)).ConfigureAwait(true) is not null)
        {
            ReceiveReference = null;
            await LoadReceiptsAsync().ConfigureAwait(true);
            await LoadOpenInvoicesAsync().ConfigureAwait(true);
            await LoadDocumentsAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task VoidReceiptAsync(CustomerReceiptDto? receipt)
    {
        if (receipt is { Voided: false } && await SendAsync(HttpMethod.Post, SalesDocApi.VoidReceipt(receipt.Id), new { }).ConfigureAwait(true) is not null)
        {
            await LoadReceiptsAsync().ConfigureAwait(true);
            await LoadOpenInvoicesAsync().ConfigureAwait(true);
        }
    }

    // ---- statements --------------------------------------------------------------------------

    public ObservableCollection<CustomerStatementRowDto> StatementRows { get; } = [];

    [ObservableProperty]
    public partial OptionItem? StatementCustomer { get; set; }

    [ObservableProperty]
    public partial string? StatementSummary { get; set; }

    partial void OnStatementCustomerChanged(OptionItem? value) => _ = LoadStatementAsync();

    private async Task LoadStatementAsync()
    {
        if (StatementCustomer?.Id is not { } id)
        {
            return;
        }

        var st = await api.GetAsync<CustomerStatementDto>(SalesDocApi.CustomerStatement(id)).ConfigureAwait(true);
        StatementRows.ReplaceAll(st?.Rows ?? []);
        StatementSummary = st is null ? null : string.Format(T.Culture, T["Sal_StatementSummary"], PosViewModel.Money(st.Balance), PosViewModel.Money(st.Overdue));
    }

    [RelayCommand]
    private async Task PrintStatementAsync()
    {
        if (StatementCustomer?.Id is { } id && await Printing.DocumentPreview.ShowAsync(api, SalesDocApi.StatementPrint(id), "Sal_TabStatements", PrintSlots.Sales)
                .ConfigureAwait(true) is { } error)
        {
            Show(error, error: true);
        }
    }

    // ---- email ---------------------------------------------------------------------------------

    [ObservableProperty]
    public partial string? EmailTo { get; set; }

    [RelayCommand]
    private Task EmailDocumentAsync() =>
        Current is null ? Task.CompletedTask : QueueEmailAsync($"{SalesDocApi.Document(Current.Summary.Id)}/email");

    [RelayCommand]
    private Task EmailStatementAsync() =>
        StatementCustomer?.Id is { } id ? QueueEmailAsync($"{SalesDocApi.CustomerStatement(id)}/email") : Task.CompletedTask;

    private async Task QueueEmailAsync(string route)
    {
        try
        {
            var r = await api.SendJsonAsync<EmailResult>(HttpMethod.Post, route, new EmailDocumentRequest(EmailTo ?? string.Empty, null)).ConfigureAwait(true);
            var key = r is { Success: true } ? "Email_Queued" : "EmailErr_" + (r?.ErrorCode ?? "failed").Replace('.', '_');
            var text = T[key];
            Show(text.StartsWith('[') ? r?.ErrorMessage ?? T["Common_Error"] : text, error: r is not { Success: true });
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    // ---- targets -------------------------------------------------------------------------------

    public ObservableCollection<SalesTargetRow> Targets { get; } = [];

    [ObservableProperty]
    public partial double TargetYear { get; set; } = DateTime.Today.Year;

    [RelayCommand]
    private async Task LoadTargetsAsync()
    {
        try
        {
            var branches = (await api.ListBranchesAsync().ConfigureAwait(true)).ToDictionary(b => b.Id, b => b.Name);
            var rows = await api.GetAsync<List<SalesTargetRowDto>>($"{SalesTargetApi.Targets}?year={(int)TargetYear}").ConfigureAwait(true) ?? [];
            var months = Enumerable.Range(1, 12).ToList();
            var keys = new List<Guid?> { null };
            keys.AddRange(branches.Keys.Select(k => (Guid?)k));
            Targets.ReplaceAll(keys.SelectMany(b => months.Select(m =>
            {
                var r = rows.FirstOrDefault(x => x.BranchId == b && x.Month == m);
                return new SalesTargetRow(b, b is { } id ? branches.GetValueOrDefault(id) ?? "?" : T["Sal_WholeCompany"], (int)TargetYear, m,
                    new DateTime(2000, m, 1).ToString("MMMM", T.Culture), (double)(r?.Target ?? 0), r?.Actual ?? 0, r?.Percent ?? 0);
            })));
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private async Task SaveTargetAsync(SalesTargetRow? row)
    {
        if (row is null)
        {
            return;
        }

        var r = await api.SendJsonAsync<SalesDocResult>(HttpMethod.Put, SalesTargetApi.Targets, new SaveSalesTargetRequest(row.BranchId, row.Year, row.Month, (decimal)row.Target))
            .ConfigureAwait(true);
        Show(r is { Success: true } ? T["Users_Saved"] : r?.ErrorMessage ?? T["Common_Error"], r is not { Success: true });
        await LoadTargetsAsync().ConfigureAwait(true);
    }

    // ---- shared ------------------------------------------------------------------------------

    private async Task<SalesDocResult?> SendAsync(HttpMethod method, string route, object body)
    {
        try
        {
            var r = await api.SendJsonAsync<SalesDocResult>(method, route, body).ConfigureAwait(true);
            if (r is not { Success: true })
            {
                var key = T["SalErr_" + (r?.ErrorCode ?? "failed").Replace('.', '_')];
                Show(key.StartsWith('[') ? r?.ErrorMessage ?? T["Common_Error"] : key, error: true);
                return null;
            }

            Show(r.Number is { } n ? string.Format(T.Culture, T["Trs_SavedNumber"], n) : T["Users_Saved"], error: false);
            return r;
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
            return null;
        }
    }

    private void Show(string text, bool error) => (Message, MessageIsError) = (text, error);
}

public sealed record SalesDocRow(Guid Id, string Number, string Type, string Status, string Customer, string Date, string Due, string Reference, string Total,
    string Outstanding)
{
    public SalesDocRow(SalesDocSummaryDto d, LocalizationManager t)
        : this(d.Id, d.Number.Length == 0 ? t["Pur_Draft"] : d.Number, t["SalDoc_" + d.Type], t["PurStatus_" + d.Status], d.Customer, d.Date.ToString("d", t.Culture),
            d.DueDate?.ToString("d", t.Culture) ?? string.Empty, d.CustomerReference ?? string.Empty, PosViewModel.Money(d.Total),
            d.Outstanding == 0 ? string.Empty : PosViewModel.Money(d.Outstanding))
    {
    }
}

public sealed partial class SalesTargetRow(Guid? branchId, string branch, int year, int month, string monthName, double target, decimal actual, decimal percent)
    : ObservableObject
{
    public Guid? BranchId { get; } = branchId;

    public string Branch { get; } = branch;

    public int Year { get; } = year;

    public int Month { get; } = month;

    public string MonthName { get; } = monthName;

    public string ActualText { get; } = PosViewModel.Money(actual);

    public string PercentText { get; } = percent == 0 ? string.Empty : $"{percent:0.#} %";

    [ObservableProperty]
    public partial double Target { get; set; } = target;
}

public sealed partial class SalesEditLine(ObservableCollection<OptionItem> products, ObservableCollection<OptionItem> units, ObservableCollection<OptionItem> taxes)
    : ObservableObject
{
    public ObservableCollection<OptionItem> Products { get; } = products;

    public ObservableCollection<OptionItem> Units { get; } = units;

    public ObservableCollection<OptionItem> Taxes { get; } = taxes;

    [ObservableProperty]
    public partial OptionItem? Product { get; set; } = products.FirstOrDefault();

    [ObservableProperty]
    public partial string? Description { get; set; }

    [ObservableProperty]
    public partial double Qty { get; set; } = 1;

    [ObservableProperty]
    public partial OptionItem? Unit { get; set; }

    [ObservableProperty]
    public partial double UnitPrice { get; set; }

    [ObservableProperty]
    public partial bool IncludesTax { get; set; }

    [ObservableProperty]
    public partial double Discount { get; set; }

    /// <summary>A tax picked on the line; the first entry ("product's tax") keeps the product's own taxes.</summary>
    [ObservableProperty]
    public partial OptionItem? Tax { get; set; } = taxes.FirstOrDefault();

    public IReadOnlyList<Guid> TaxCodes { get; set; } = [];

    public Guid? SourceLineId { get; set; }
}

public partial class SalesDocsView
{
    public SalesDocsView() => InitializeComponent();
}
