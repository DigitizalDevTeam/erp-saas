using System.Collections.ObjectModel;
using System.Globalization;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;
using ErpPos.Identity.Contracts;
using ErpPos.Sales.Contracts;
using ErpPos.Settings.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>
/// Recurring billing (erp-saas Billing Contracts): contracts with lines billed every N months, their invoices,
/// pause / resume / end, renewals, and what is due soon. The Hub makes the invoices every hour.
/// </summary>
public sealed partial class BillingContractsViewModel(IdentityApi api) : ObservableObject, IPageActivated, INavTarget
{
    private static LocalizationManager T => LocalizationManager.Instance;

    public ObservableCollection<ContractRow> Contracts { get; } = [];

    public ObservableCollection<ContractRow> Upcoming { get; } = [];

    public ObservableCollection<ContractLineRow> Lines { get; } = [];

    public ObservableCollection<BillingOccurrenceDto> Invoices { get; } = [];

    public ObservableCollection<CustomerDto> Customers { get; } = [];

    public ObservableCollection<OptionItem> Taxes { get; } = [];

    public IReadOnlyList<OptionItem> Intervals { get; } =
        [new(null, "Billing_Every1", 1), new(null, "Billing_Every3", 3), new(null, "Billing_Every6", 6), new(null, "Billing_Every12", 12)];

    public bool CanManage => api.PermissionLevel(SalesDocPermissions.Manage) != PermissionMode.None;

    private Guid? _id;

    [ObservableProperty]
    public partial int TabIndex { get; set; }

    [ObservableProperty]
    public partial ContractRow? Selected { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(IsActive), nameof(IsSaved))]
    public partial int Status { get; set; }

    public bool IsActive => Status == 0;

    public bool IsSaved => _id is not null;

    public string StatusText => _id is null ? T["Billing_New"] : T["BillingStatus_" + Status.ToString(CultureInfo.InvariantCulture)];

    [ObservableProperty]
    public partial string? Number { get; set; }

    [ObservableProperty]
    public partial CustomerDto? Customer { get; set; }

    [ObservableProperty]
    public partial string? Title { get; set; }

    [ObservableProperty]
    public partial DateTime StartDate { get; set; } = new(DateTime.Today.Year, DateTime.Today.Month, 1);

    [ObservableProperty]
    public partial OptionItem? Interval { get; set; }

    [ObservableProperty]
    public partial DateTime? EndDate { get; set; }

    [ObservableProperty]
    public partial double DueDays { get; set; } = 30;

    [ObservableProperty]
    public partial bool AutoIssue { get; set; } = true;

    [ObservableProperty]
    public partial string? Note { get; set; }

    [ObservableProperty]
    public partial string? NextText { get; set; }

    [ObservableProperty]
    public partial string? Message { get; set; }

    [ObservableProperty]
    public partial bool MessageIsError { get; set; }

    public void OnActivated()
    {
        OnPropertyChanged(nameof(CanManage));
        Interval ??= Intervals[0];
        LoadCommand.Execute(null);
    }

    public void Go(int tab) => TabIndex = tab;

    partial void OnSelectedChanged(ContractRow? value)
    {
        if (value is not null)
        {
            _ = OpenAsync(value.Contract.Id);
        }
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            if (Customers.Count == 0)
            {
                Customers.ReplaceAll((await api.GetAsync<List<CustomerDto>>(SalesApi.Customers).ConfigureAwait(true) ?? []).Where(c => c.IsActive && !c.IsWalkIn).OrderBy(c => c.Name));
                Taxes.ReplaceAll([OptionItem.None(), .. (await api.GetAsync<List<TaxDto>>(SettingsApi.Taxes).ConfigureAwait(true) ?? []).Where(t => t.IsActive)
                    .Select(t => new OptionItem(t.Id, $"{t.Name} ({t.RatePercent:0.##} %)"))]);
            }

            Contracts.ReplaceAll((await api.GetAsync<List<BillingContractDto>>(BillingApi.Contracts).ConfigureAwait(true) ?? []).Select(Row));
            Upcoming.ReplaceAll((await api.GetAsync<List<BillingContractDto>>($"{BillingApi.Upcoming}?days=14").ConfigureAwait(true) ?? []).Select(Row));
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    private static ContractRow Row(BillingContractDto c) => new(c, T["Billing_Every" + c.IntervalMonths.ToString(CultureInfo.InvariantCulture)],
        T["BillingStatus_" + c.Status.ToString(CultureInfo.InvariantCulture)]);

    private async Task OpenAsync(Guid id)
    {
        try
        {
            var c = await api.GetAsync<BillingContractDto>(BillingApi.Contract(id)).ConfigureAwait(true);
            if (c is null)
            {
                return;
            }

            _id = c.Id;
            (Number, Title, StartDate, EndDate, DueDays, AutoIssue, Note) =
                (c.Number, c.Title, c.StartDate.ToDateTime(TimeOnly.MinValue), c.EndDate?.ToDateTime(TimeOnly.MinValue), c.DueDays, c.AutoIssue, c.Note);
            Customer = Customers.FirstOrDefault(x => x.Id == c.CustomerId);
            Interval = Intervals.FirstOrDefault(i => i.Value == c.IntervalMonths) ?? Intervals[0];
            Lines.ReplaceAll(c.Lines.Select(l => new ContractLineRow { ProductId = l.ProductId, Description = l.Description, Qty = (double)l.Qty, UnitPrice = (double)l.UnitPrice,
                Tax = Taxes.FirstOrDefault(t => t.Id == l.TaxCodeId) ?? Taxes.FirstOrDefault() }));
            Invoices.ReplaceAll(c.Invoices);
            NextText = string.Format(T.Culture, T["Billing_Next"], c.NextDate.ToString("d", T.Culture), PosViewModel.Money(c.PeriodTotal), c.Revision);
            Status = c.Status;
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(IsSaved));
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private void New()
    {
        (_id, Selected) = (null, null);
        (Number, Title, StartDate, EndDate, DueDays, AutoIssue, Note, NextText) = (null, null, new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1), null, 30, true, null, null);
        Customer = null;
        Interval = Intervals[0];
        Lines.ReplaceAll([new ContractLineRow { Qty = 1, Tax = Taxes.Skip(1).FirstOrDefault() ?? Taxes.FirstOrDefault() }]);
        Invoices.Clear();
        Status = 0;
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(IsSaved));
    }

    [RelayCommand]
    private void AddLine() => Lines.Add(new ContractLineRow { Qty = 1, Tax = Lines.LastOrDefault()?.Tax ?? Taxes.FirstOrDefault() });

    [RelayCommand]
    private void RemoveLine(ContractLineRow? line)
    {
        if (line is not null)
        {
            Lines.Remove(line);
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (Customer is null)
        {
            Show(T["Billing_ChooseCustomer"], error: true);
            return;
        }

        var request = new SaveBillingContractRequest(Customer.Id, Title, DateOnly.FromDateTime(StartDate), Interval?.Value ?? 1, EndDate is { } e ? DateOnly.FromDateTime(e) : null,
            (int)DueDays, AutoIssue, Note,
            Lines.Where(l => !string.IsNullOrWhiteSpace(l.Description)).Select(l => new BillingLineRequest(l.ProductId, l.Description!, (decimal)l.Qty, (decimal)l.UnitPrice, l.Tax?.Id))
                .ToList());
        var r = await SendAsync(_id is null ? HttpMethod.Post : HttpMethod.Put, _id is { } id ? BillingApi.Contract(id) : BillingApi.Contracts, request).ConfigureAwait(true);
        if (r is { Success: true, Id: { } newId })
        {
            await LoadAsync().ConfigureAwait(true);
            await OpenAsync(newId).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private Task PauseAsync() => SetStatusAsync(1);

    [RelayCommand]
    private Task ResumeAsync() => SetStatusAsync(0);

    [RelayCommand]
    private Task EndAsync() => SetStatusAsync(2);

    private async Task SetStatusAsync(int status)
    {
        if (_id is { } id && await SendAsync(HttpMethod.Post, BillingApi.Status(id), new BillingStatusRequest(status)).ConfigureAwait(true) is { Success: true })
        {
            await LoadAsync().ConfigureAwait(true);
            await OpenAsync(id).ConfigureAwait(true);
        }
    }

    /// <summary>Makes the invoices due today now (instead of waiting for the Hub's hourly run).</summary>
    [RelayCommand]
    private async Task RunNowAsync()
    {
        try
        {
            var r = await api.SendJsonAsync<BillingRunResultDto>(HttpMethod.Post, BillingApi.Run, new { }).ConfigureAwait(true);
            if (r is null)
            {
                Show(T["Common_Error"], error: true);
                return;
            }

            Show(r.Errors.Count == 0 ? string.Format(T.Culture, T["Billing_RunDone"], r.Invoices) : string.Join("\n", r.Errors), r.Errors.Count > 0);
            await LoadAsync().ConfigureAwait(true);
            if (_id is { } id)
            {
                await OpenAsync(id).ConfigureAwait(true);
            }
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    private async Task<SalesDocResult?> SendAsync(HttpMethod method, string route, object body)
    {
        try
        {
            var r = await api.SendJsonAsync<SalesDocResult>(method, route, body).ConfigureAwait(true);
            Show(r is { Success: true } ? T["Users_Saved"] : r?.ErrorMessage ?? T["Common_Error"], r is not { Success: true });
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

public sealed record ContractRow(BillingContractDto Contract, string Interval, string Status);

public sealed partial class ContractLineRow : ObservableObject
{
    public Guid? ProductId { get; init; }

    [ObservableProperty]
    public partial string? Description { get; set; }

    [ObservableProperty]
    public partial double Qty { get; set; }

    [ObservableProperty]
    public partial double UnitPrice { get; set; }

    [ObservableProperty]
    public partial OptionItem? Tax { get; set; }
}

public partial class BillingContractsView
{
    public BillingContractsView() => InitializeComponent();
}
