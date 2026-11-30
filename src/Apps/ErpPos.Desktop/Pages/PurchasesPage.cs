using System.Collections.ObjectModel;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;
using ErpPos.Identity.Contracts;
using ErpPos.Inventory.Contracts;
using ErpPos.Purchases.Contracts;
using ErpPos.Settings.Contracts;
using ErpPos.Treasury.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>
/// Purchases (Phase 3 part 2): purchase documents of every type in one list with an editor
/// (draft → issue → convert → void / print), suppliers with their balance, and supplier payments.
/// </summary>
public sealed partial class PurchasesViewModel(IdentityApi api) : ObservableObject, IPageActivated
{
    private static LocalizationManager T => LocalizationManager.Instance;

    /// <summary>What each type can be converted to (same life cycle as the server).</summary>
    private static readonly Dictionary<int, int[]> NextTypes = new() { [0] = [1, 2, 4], [1] = [2, 4], [2] = [3, 4], [3] = [4], [4] = [5, 6] };

    public IReadOnlyList<OptionItem> Types { get; } = Enumerable.Range(0, 7).Select(i => new OptionItem(null, "PurDoc_" + i, i)).ToList();

    public IReadOnlyList<OptionItem> TypeFilters { get; } =
        [new(null, "Acc_SourceAll", -1), .. Enumerable.Range(0, 7).Select(i => new OptionItem(null, "PurDoc_" + i, i))];

    public ObservableCollection<OptionItem> VendorOptions { get; } = [];

    public ObservableCollection<OptionItem> WarehouseOptions { get; } = [];

    public ObservableCollection<OptionItem> UnitOptions { get; } = [];

    public ObservableCollection<OptionItem> ProductOptions { get; } = [];

    public ObservableCollection<OptionItem> TaxOptions { get; } = [];

    public ObservableCollection<OptionItem> MoneyAccounts { get; } = [];

    private Dictionary<Guid, ProductSummary> _products = [];

    public bool CanManage => api.PermissionLevel(PurchasesPermissions.Manage) != PermissionMode.None;

    public bool CanPay => api.PermissionLevel(PurchasesPermissions.Pay) != PermissionMode.None;

    [ObservableProperty]
    public partial string? Message { get; set; }

    [ObservableProperty]
    public partial bool MessageIsError { get; set; }

    public void OnActivated()
    {
        OnPropertyChanged(nameof(CanManage));
        OnPropertyChanged(nameof(CanPay));
        LoadCommand.Execute(null);
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            var vendors = await api.GetAsync<List<VendorDto>>(PurchasesApi.Vendors + "?includeInactive=true").ConfigureAwait(true) ?? [];
            VendorRows.ReplaceAll(vendors.Select(v => new VendorRow(v)));
            VendorOptions.ReplaceAll(vendors.Where(v => v.IsActive).Select(v => new OptionItem(v.Id, v.Name)));
            WarehouseOptions.ReplaceAll((await api.GetAsync<List<IdName>>(InventoryApi.Warehouses).ConfigureAwait(true) ?? []).Select(w => new OptionItem(w.Id, w.Name)));
            UnitOptions.ReplaceAll((await api.GetAsync<List<UnitDto>>(InventoryApi.Units).ConfigureAwait(true) ?? []).Where(u => u.IsActive).Select(u => new OptionItem(u.Id, u.Symbol)));
            var products = await api.GetAsync<List<ProductSummary>>(InventoryApi.Products).ConfigureAwait(true) ?? [];
            _products = products.ToDictionary(p => p.Id);
            ProductOptions.ReplaceAll([new OptionItem(null, "Pur_FreeText"), .. products.Select(p => new OptionItem(p.Id, $"{p.Code} · {p.Name}"))]);
            TaxOptions.ReplaceAll([OptionItem.None(), .. (await api.GetAsync<List<TaxDto>>(SettingsApi.Taxes).ConfigureAwait(true) ?? []).Where(t => t.IsActive)
                .Select(t => new OptionItem(t.Id, $"{t.Code} ({t.RatePercent:0.##}%)"))]);
            if (CanPay)
            {
                MoneyAccounts.ReplaceAll((await api.GetAsync<List<MoneyAccountDto>>(TreasuryApi.Accounts).ConfigureAwait(true) ?? []).Where(a => a.Kind != 3)
                    .Select(a => new OptionItem(a.Id, $"{a.Code} · {a.Name}")));
                PayAccount ??= MoneyAccounts.FirstOrDefault();
                await LoadPaymentsAsync().ConfigureAwait(true);
            }

            FilterType ??= TypeFilters[0];
            await LoadDocumentsAsync().ConfigureAwait(true);
            await LoadExpensesAsync().ConfigureAwait(true);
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

    // ---- document list -----------------------------------------------------------------------

    public ObservableCollection<PurchaseDocRow> Documents { get; } = [];

    [ObservableProperty]
    public partial OptionItem? FilterType { get; set; }

    [ObservableProperty]
    public partial DateTime From { get; set; } = DateTime.Today.AddDays(-90);

    [ObservableProperty]
    public partial DateTime To { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial string? Search { get; set; }

    [ObservableProperty]
    public partial PurchaseDocRow? SelectedDocument { get; set; }

    [RelayCommand]
    private async Task LoadDocumentsAsync()
    {
        var type = FilterType is { Value: >= 0 } f ? $"&type={f.Value}" : string.Empty;
        var q = string.IsNullOrWhiteSpace(Search) ? string.Empty : "&q=" + Uri.EscapeDataString(Search.Trim());
        var list = await api.GetAsync<List<PurchaseDocSummaryDto>>($"{PurchasesApi.Documents}?from={From:yyyy-MM-dd}&to={To:yyyy-MM-dd}{type}{q}").ConfigureAwait(true) ?? [];
        Documents.ReplaceAll(list.Select(d => new PurchaseDocRow(d, T)));
    }

    partial void OnSelectedDocumentChanged(PurchaseDocRow? value)
    {
        if (value is not null)
        {
            _ = OpenAsync(value.Id);
        }
    }

    // ---- editor ------------------------------------------------------------------------------

    public ObservableCollection<PurchaseEditLine> EditLines { get; } = [];

    public ObservableCollection<OptionItem> ConvertTargets { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDraft), nameof(IsIssued), nameof(EditTitle), nameof(IsNew))]
    public partial PurchaseDocDto? Current { get; set; }

    public bool IsNew => Current is null;

    public bool IsDraft => Current is null || Current.Summary.Status == 0;

    public bool IsIssued => Current is { Summary.Status: 1 or 2 };

    public string EditTitle => Current is null
        ? T["Pur_New"]
        : $"{T["PurDoc_" + Current.Summary.Type]} {(Current.Summary.Number.Length == 0 ? T["Pur_Draft"] : Current.Summary.Number)} · {T["PurStatus_" + Current.Summary.Status]}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGoodsReceived))]
    public partial OptionItem? EditType { get; set; }

    public bool IsGoodsReceived => EditType?.Value == 3;

    [ObservableProperty]
    public partial OptionItem? EditVendor { get; set; }

    [ObservableProperty]
    public partial DateTime EditDate { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial DateTime? EditDueDate { get; set; }

    [ObservableProperty]
    public partial OptionItem? EditWarehouse { get; set; }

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
        (EditType, EditVendor, EditDate, EditDueDate, EditReference, EditNote) = (Types[2], VendorOptions.FirstOrDefault(), DateTime.Today, null, null, null);
        EditWarehouse = WarehouseOptions.FirstOrDefault();
        EditLines.Clear();
        AddLine();
        ConvertTargets.Clear();
        UpdateTotals();
    }

    private async Task OpenAsync(Guid id)
    {
        var d = await api.GetAsync<PurchaseDocDto>(PurchasesApi.Document(id)).ConfigureAwait(true);
        if (d is null)
        {
            return;
        }

        Current = d;
        EditType = Types[d.Summary.Type];
        EditVendor = VendorOptions.FirstOrDefault(v => v.Id == d.Summary.VendorId) ?? new OptionItem(d.Summary.VendorId, d.Summary.Vendor);
        (EditDate, EditDueDate, EditReference, EditNote) = (d.Summary.Date.ToDateTime(TimeOnly.MinValue), d.Summary.DueDate?.ToDateTime(TimeOnly.MinValue),
            d.Summary.SupplierReference, d.Note);
        EditWarehouse = WarehouseOptions.FirstOrDefault(w => w.Id == d.WarehouseId) ?? WarehouseOptions.FirstOrDefault();
        EditLines.Clear();
        foreach (var l in d.Lines)
        {
            var line = NewLine();
            line.Product = ProductOptions.FirstOrDefault(p => p.Id == l.ProductId) ?? ProductOptions[0];
            (line.Description, line.Qty, line.UnitCost, line.Discount, line.LotNo, line.SourceLineId, line.OpenQty) =
                (l.Description, (double)l.Qty, (double)l.UnitCost, (double)l.Discount, l.LotNo, l.SourceLineId, l.OpenQty);
            line.Unit = UnitOptions.FirstOrDefault(u => u.Id == l.UnitId);
            line.Tax = TaxOptions.FirstOrDefault(t => l.TaxCodeIds.Count > 0 && t.Id == l.TaxCodeIds[0]) ?? TaxOptions[0];
            EditLines.Add(line);
        }

        ConvertTargets.ReplaceAll(NextTypes.GetValueOrDefault(d.Summary.Type, []).Select(t => Types[t]));
        ConvertTo = ConvertTargets.FirstOrDefault();
        UpdateTotals();
    }

    private PurchaseEditLine NewLine()
    {
        var line = new PurchaseEditLine(ProductOptions, UnitOptions, TaxOptions);
        line.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PurchaseEditLine.Product) && line.Product?.Id is { } pid && _products.TryGetValue(pid, out var p))
            {
                line.Description ??= p.Name;
                line.Unit ??= UnitOptions.FirstOrDefault(u => u.Text == p.BaseUnit);
            }

            UpdateTotals();
        };
        return line;
    }

    [RelayCommand]
    private void AddLine() => EditLines.Add(NewLine());

    [RelayCommand]
    private void RemoveLine(PurchaseEditLine? line)
    {
        if (line is not null && EditLines.Count > 1)
        {
            EditLines.Remove(line);
            UpdateTotals();
        }
    }

    private void UpdateTotals()
    {
        var net = EditLines.Sum(l => Math.Round((decimal)l.Qty * (decimal)l.UnitCost - (decimal)l.Discount, 2));
        var vat = EditLines.Sum(l => Math.Round((Math.Round((decimal)l.Qty * (decimal)l.UnitCost - (decimal)l.Discount, 2)) * l.TaxRate / 100, 2));
        EditTotals = string.Format(T.Culture, T["Pur_Totals"], PosViewModel.Money(net), PosViewModel.Money(vat), PosViewModel.Money(net + vat));
    }

    private SavePurchaseDocumentRequest Request() => new(EditType?.Value ?? 2, EditVendor?.Id ?? Guid.Empty, DateOnly.FromDateTime(EditDate),
        EditDueDate is { } due ? DateOnly.FromDateTime(due) : null, IsGoodsReceived ? EditWarehouse?.Id : null, EditReference, EditNote,
        EditLines.Where(l => l.Qty > 0).Select(l => new PurchaseLineRequest(l.Product?.Id, null, l.Description, (decimal)l.Qty, l.Unit?.Id, (decimal)l.UnitCost,
            (decimal)l.Discount, l.Tax?.Id is { } tax ? [tax] : [], l.LotNo, null, null, l.SourceLineId)).ToList(), Current?.Summary.SourceDocumentId);

    [RelayCommand]
    private async Task SaveDraftAsync()
    {
        var id = Current?.Summary.Id;
        if (await SendAsync(id is null ? HttpMethod.Post : HttpMethod.Put, id is null ? PurchasesApi.Documents : PurchasesApi.Document(id.Value), Request()).ConfigureAwait(true)
            is { } r)
        {
            await LoadDocumentsAsync().ConfigureAwait(true);
            await OpenAsync(r.Id!.Value).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task IssueAsync()
    {
        // Saves the draft first, so what is on screen is what gets issued.
        var id = Current?.Summary.Id;
        var saved = await SendAsync(id is null ? HttpMethod.Post : HttpMethod.Put, id is null ? PurchasesApi.Documents : PurchasesApi.Document(id.Value), Request())
            .ConfigureAwait(true);
        if (saved?.Id is { } docId && await SendAsync(HttpMethod.Post, PurchasesApi.Issue(docId), new { }).ConfigureAwait(true) is not null)
        {
            await LoadDocumentsAsync().ConfigureAwait(true);
            await OpenAsync(docId).ConfigureAwait(true);
            await LoadVendorsOnlyAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task ConvertAsync()
    {
        if (Current is null || ConvertTo is null)
        {
            return;
        }

        if (await SendAsync(HttpMethod.Post, PurchasesApi.Convert(Current.Summary.Id), new ConvertDocumentRequest(ConvertTo.Value)).ConfigureAwait(true) is { Id: { } id })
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

        if (await SendAsync(HttpMethod.Post, PurchasesApi.Void(Current.Summary.Id), new VoidPurchaseRequest(VoidReason ?? string.Empty)).ConfigureAwait(true) is not null)
        {
            VoidReason = null;
            var wasDraft = Current.Summary.Status == 0;
            await LoadDocumentsAsync().ConfigureAwait(true);
            if (wasDraft)
            {
                NewDocument();
            }
            else
            {
                await OpenAsync(Current.Summary.Id).ConfigureAwait(true);
            }

            await LoadVendorsOnlyAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task PrintAsync()
    {
        if (Current is not null && await Printing.DocumentPreview.ShowAsync(api, PurchasesApi.Print(Current.Summary.Id), "PurDoc_" + Current.Summary.Type, PrintSlots.Purchases)
                .ConfigureAwait(true) is { } error)
        {
            Show(error, error: true);
        }
    }

    // ---- vendors -----------------------------------------------------------------------------

    public ObservableCollection<VendorRow> VendorRows { get; } = [];

    private async Task LoadVendorsOnlyAsync()
    {
        var vendors = await api.GetAsync<List<VendorDto>>(PurchasesApi.Vendors + "?includeInactive=true").ConfigureAwait(true) ?? [];
        VendorRows.ReplaceAll(vendors.Select(v => new VendorRow(v)));
    }

    [RelayCommand]
    private void AddVendor() => VendorRows.Insert(0, new VendorRow(new VendorDto(Guid.Empty, string.Empty, string.Empty, null, null, null, null, 30, true, null, 0, 0)));

    [RelayCommand]
    private async Task SaveVendorAsync(VendorRow? row)
    {
        if (row is null)
        {
            return;
        }

        var body = new SaveVendorRequest(string.IsNullOrWhiteSpace(row.Code) ? null : row.Code, row.Name ?? string.Empty, row.TaxNumber, row.Phone, row.Email, row.Address,
            (int)row.PaymentDays, row.IsActive, null);
        if (await SendAsync(row.Id == Guid.Empty ? HttpMethod.Post : HttpMethod.Put, row.Id == Guid.Empty ? PurchasesApi.Vendors : $"{PurchasesApi.Vendors}/{row.Id}", body)
                .ConfigureAwait(true) is not null)
        {
            await LoadAsync().ConfigureAwait(true);
        }
    }

    // ---- payments ----------------------------------------------------------------------------

    public ObservableCollection<SupplierPaymentDto> Payments { get; } = [];

    public ObservableCollection<PurchaseDocRow> OpenBills { get; } = [];

    [ObservableProperty]
    public partial OptionItem? PayVendor { get; set; }

    [ObservableProperty]
    public partial OptionItem? PayAccount { get; set; }

    [ObservableProperty]
    public partial double PayAmount { get; set; }

    [ObservableProperty]
    public partial DateTime PayDate { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial string? PayReference { get; set; }

    partial void OnPayVendorChanged(OptionItem? value) => _ = LoadOpenBillsAsync();

    private async Task LoadOpenBillsAsync()
    {
        if (PayVendor?.Id is not { } vendor)
        {
            OpenBills.Clear();
            return;
        }

        var bills = await api.GetAsync<List<PurchaseDocSummaryDto>>($"{PurchasesApi.Documents}?type=4&status=1&vendorId={vendor}&from=2000-01-01&to={DateTime.Today:yyyy-MM-dd}")
            .ConfigureAwait(true) ?? [];
        OpenBills.ReplaceAll(bills.OrderBy(b => b.DueDate ?? b.Date).Select(b => new PurchaseDocRow(b, T)));
        PayAmount = (double)bills.Sum(b => b.Outstanding);
    }

    private async Task LoadPaymentsAsync() =>
        Payments.ReplaceAll(await api.GetAsync<List<SupplierPaymentDto>>(PurchasesApi.Payments).ConfigureAwait(true) ?? []);

    [RelayCommand]
    private async Task PayAsync()
    {
        if (PayVendor?.Id is not { } vendor || PayAccount?.Id is not { } account)
        {
            return;
        }

        if (await SendAsync(HttpMethod.Post, PurchasesApi.Payments, new CreateSupplierPaymentRequest(vendor, account, DateOnly.FromDateTime(PayDate), (decimal)PayAmount,
                PayReference, null)).ConfigureAwait(true) is not null)
        {
            PayReference = null;
            await LoadPaymentsAsync().ConfigureAwait(true);
            await LoadOpenBillsAsync().ConfigureAwait(true);
            await LoadVendorsOnlyAsync().ConfigureAwait(true);
            await LoadDocumentsAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task VoidPaymentAsync(SupplierPaymentDto? payment)
    {
        if (payment is { Voided: false } && await SendAsync(HttpMethod.Post, PurchasesApi.VoidPayment(payment.Id), new { }).ConfigureAwait(true) is not null)
        {
            await LoadPaymentsAsync().ConfigureAwait(true);
            await LoadOpenBillsAsync().ConfigureAwait(true);
            await LoadVendorsOnlyAsync().ConfigureAwait(true);
        }
    }

    // ---- email ---------------------------------------------------------------------------------

    [ObservableProperty]
    public partial string? EmailTo { get; set; }

    [RelayCommand]
    private async Task EmailDocumentAsync()
    {
        if (Current is null)
        {
            return;
        }

        try
        {
            var r = await api.SendJsonAsync<EmailResult>(HttpMethod.Post, $"{PurchasesApi.Document(Current.Summary.Id)}/email", new EmailDocumentRequest(EmailTo ?? string.Empty, null))
                .ConfigureAwait(true);
            var text = T[r is { Success: true } ? "Email_Queued" : "EmailErr_" + (r?.ErrorCode ?? "failed").Replace('.', '_')];
            Show(text.StartsWith('[') ? r?.ErrorMessage ?? T["Common_Error"] : text, error: r is not { Success: true });
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    // ---- expenses ----------------------------------------------------------------------------

    public ObservableCollection<ExpenseCategoryRow> CategoryRows { get; } = [];

    public ObservableCollection<OptionItem> CategoryOptions { get; } = [];

    public ObservableCollection<OptionItem> PaidFromOptions { get; } = [];

    public ObservableCollection<OptionItem> ExpenseVendorOptions { get; } = [];

    public ObservableCollection<ExpenseDto> Expenses { get; } = [];

    [ObservableProperty]
    public partial DateTime ExpenseDate { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial OptionItem? ExpenseCategory { get; set; }

    [ObservableProperty]
    public partial string? ExpenseDescription { get; set; }

    [ObservableProperty]
    public partial double ExpenseAmount { get; set; }

    [ObservableProperty]
    public partial OptionItem? ExpenseTax { get; set; }

    [ObservableProperty]
    public partial OptionItem? ExpenseVendor { get; set; }

    [ObservableProperty]
    public partial OptionItem? ExpensePaidFrom { get; set; }

    [ObservableProperty]
    public partial string? ExpenseReference { get; set; }

    [ObservableProperty]
    public partial DateTime ExpensesFrom { get; set; } = DateTime.Today.AddDays(-30);

    [ObservableProperty]
    public partial DateTime ExpensesTo { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial string? ExpenseVoidReason { get; set; }

    [RelayCommand]
    private async Task LoadExpensesAsync()
    {
        try
        {
            var categories = await api.GetAsync<List<ExpenseCategoryDto>>(ExpensesApi.Categories).ConfigureAwait(true) ?? [];
            CategoryRows.ReplaceAll(categories.Select(c => new ExpenseCategoryRow(c.Id, c.Name, c.IsActive)));
            CategoryOptions.ReplaceAll(categories.Where(c => c.IsActive).Select(c => new OptionItem(c.Id, c.Name)));
            ExpenseCategory = CategoryOptions.FirstOrDefault(c => c.Id == ExpenseCategory?.Id) ?? CategoryOptions.FirstOrDefault();
            PaidFromOptions.ReplaceAll([new OptionItem(null, "Exp_OnAccount"), .. MoneyAccounts]);
            ExpensePaidFrom ??= PaidFromOptions.Count > 1 ? PaidFromOptions[1] : PaidFromOptions[0];
            ExpenseVendorOptions.ReplaceAll([OptionItem.None(), .. VendorOptions]);
            ExpenseVendor ??= ExpenseVendorOptions[0];
            ExpenseTax ??= TaxOptions.FirstOrDefault();
            Expenses.ReplaceAll(await api.GetAsync<List<ExpenseDto>>($"{ExpensesApi.Expenses}?from={ExpensesFrom:yyyy-MM-dd}&to={ExpensesTo:yyyy-MM-dd}").ConfigureAwait(true) ?? []);
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private void AddCategory() => CategoryRows.Insert(0, new ExpenseCategoryRow(Guid.Empty, string.Empty, true));

    [RelayCommand]
    private async Task SaveCategoryAsync(ExpenseCategoryRow? row)
    {
        if (row is not null && await SendAsync(row.Id == Guid.Empty ? HttpMethod.Post : HttpMethod.Put,
                row.Id == Guid.Empty ? ExpensesApi.Categories : $"{ExpensesApi.Categories}/{row.Id}", new SaveExpenseCategoryRequest(row.Name ?? string.Empty, row.IsActive))
                .ConfigureAwait(true) is not null)
        {
            await LoadExpensesAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task SaveExpenseAsync()
    {
        if (ExpenseCategory?.Id is not { } category)
        {
            Show(T["PurErr_expense_category"], error: true);
            return;
        }

        var body = new CreateExpenseRequest(DateOnly.FromDateTime(ExpenseDate), category, ExpenseDescription ?? string.Empty, (decimal)ExpenseAmount, ExpenseTax?.Id,
            ExpenseVendor?.Id, ExpenseReference, ExpensePaidFrom?.Id);
        if (await SendAsync(HttpMethod.Post, ExpensesApi.Expenses, body).ConfigureAwait(true) is not null)
        {
            (ExpenseDescription, ExpenseAmount, ExpenseReference) = (null, 0, null);
            await LoadExpensesAsync().ConfigureAwait(true);
            await LoadVendorsOnlyAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task VoidExpenseAsync(ExpenseDto? expense)
    {
        if (expense is { Status: 0 } && await SendAsync(HttpMethod.Post, ExpensesApi.Void(expense.Id), new VoidPurchaseRequest(ExpenseVoidReason ?? string.Empty))
                .ConfigureAwait(true) is not null)
        {
            ExpenseVoidReason = null;
            await LoadExpensesAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task PrintExpenseAsync(ExpenseDto? expense)
    {
        if (expense is not null && await Printing.DocumentPreview.ShowAsync(api, ExpensesApi.Print(expense.Id), "Exp_Voucher", PrintSlots.Purchases).ConfigureAwait(true)
                is { } error)
        {
            Show(error, error: true);
        }
    }

    // ---- shared ------------------------------------------------------------------------------

    private async Task<PurchaseResult?> SendAsync(HttpMethod method, string route, object body)
    {
        try
        {
            var r = await api.SendJsonAsync<PurchaseResult>(method, route, body).ConfigureAwait(true);
            if (r is not { Success: true })
            {
                var key = T["PurErr_" + (r?.ErrorCode ?? "failed").Replace('.', '_')];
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

public sealed record PurchaseDocRow(Guid Id, string Number, string Type, string Status, string Vendor, string Date, string Due, string Reference, string Total,
    string Outstanding)
{
    public PurchaseDocRow(PurchaseDocSummaryDto d, LocalizationManager t)
        : this(d.Id, d.Number.Length == 0 ? t["Pur_Draft"] : d.Number, t["PurDoc_" + d.Type], t["PurStatus_" + d.Status], d.Vendor, d.Date.ToString("d", t.Culture),
            d.DueDate?.ToString("d", t.Culture) ?? string.Empty, d.SupplierReference ?? string.Empty, PosViewModel.Money(d.Total),
            d.Outstanding == 0 ? string.Empty : PosViewModel.Money(d.Outstanding))
    {
    }
}

public sealed partial class PurchaseEditLine(ObservableCollection<OptionItem> products, ObservableCollection<OptionItem> units, ObservableCollection<OptionItem> taxes)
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
    public partial double UnitCost { get; set; }

    [ObservableProperty]
    public partial double Discount { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TaxRate))]
    public partial OptionItem? Tax { get; set; } = taxes.FirstOrDefault();

    [ObservableProperty]
    public partial string? LotNo { get; set; }

    public Guid? SourceLineId { get; set; }

    public decimal OpenQty { get; set; }

    /// <summary>The rate from the tax label "IVA16 (16%)".</summary>
    public decimal TaxRate => Tax?.Text is { } text && text.LastIndexOf('(') is var i and >= 0 && decimal.TryParse(text[(i + 1)..].TrimEnd(')', '%'),
        System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.CurrentCulture, out var rate) ? rate : 0;
}

public sealed partial class ExpenseCategoryRow(Guid id, string name, bool isActive) : ObservableObject
{
    public Guid Id { get; } = id;

    [ObservableProperty]
    public partial string? Name { get; set; } = name;

    [ObservableProperty]
    public partial bool IsActive { get; set; } = isActive;
}

public sealed partial class VendorRow : ObservableObject
{
    public VendorRow(VendorDto v)
    {
        Id = v.Id;
        (Code, Name, TaxNumber, Phone, Email, Address, PaymentDays, IsActive) = (v.Code, v.Name, v.TaxNumber, v.Phone, v.Email, v.Address, v.PaymentDays, v.IsActive);
        BalanceText = PosViewModel.Money(v.Balance);
        OverdueText = v.Overdue == 0 ? string.Empty : PosViewModel.Money(v.Overdue);
    }

    public Guid Id { get; }

    public string BalanceText { get; }

    public string OverdueText { get; }

    [ObservableProperty]
    public partial string? Code { get; set; }

    [ObservableProperty]
    public partial string? Name { get; set; }

    [ObservableProperty]
    public partial string? TaxNumber { get; set; }

    [ObservableProperty]
    public partial string? Phone { get; set; }

    [ObservableProperty]
    public partial string? Email { get; set; }

    [ObservableProperty]
    public partial string? Address { get; set; }

    [ObservableProperty]
    public partial double PaymentDays { get; set; }

    [ObservableProperty]
    public partial bool IsActive { get; set; }
}

public partial class PurchasesView
{
    public PurchasesView() => InitializeComponent();
}
