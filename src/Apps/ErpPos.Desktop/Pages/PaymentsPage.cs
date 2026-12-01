using System.Collections.ObjectModel;
using System.Globalization;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Accounting.Contracts;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;
using ErpPos.Identity.Contracts;
using ErpPos.Treasury.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>
/// Treasury approvals (erp-saas Payment Requests, Payment Batches, Advances, Cash Flow): ask for a payment, have it
/// approved by someone else, pay it alone or in a batch; advances to staff and their settlement; the forecast.
/// </summary>
public sealed partial class PaymentsViewModel(IdentityApi api) : ObservableObject, IPageActivated, INavTarget
{
    private static LocalizationManager T => LocalizationManager.Instance;

    public ObservableCollection<RequestRow> Requests { get; } = [];

    public ObservableCollection<PaymentBatchDto> Batches { get; } = [];

    public ObservableCollection<StaffAdvanceDto> Advances { get; } = [];

    public ObservableCollection<CashForecastWeekDto> Weeks { get; } = [];

    public ObservableCollection<CashForecastItemDto> WeekItems { get; } = [];

    public ObservableCollection<OptionItem> Accounts { get; } = [];

    public ObservableCollection<OptionItem> CostCentres { get; } = [];

    [ObservableProperty]
    public partial OptionItem? ReqCostCentre { get; set; }

    public bool CanApprove => api.PermissionLevel(TreasuryPermissions.Approve) != PermissionMode.None;

    public bool CanManage => api.PermissionLevel(TreasuryPermissions.Manage) != PermissionMode.None;

    [ObservableProperty]
    public partial int TabIndex { get; set; }

    // ---- request form ----
    private Guid? _requestId;

    [ObservableProperty]
    public partial RequestRow? SelectedRequest { get; set; }

    [ObservableProperty]
    public partial DateTime ReqDate { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial DateTime? ReqDue { get; set; }

    [ObservableProperty]
    public partial string? ReqPayee { get; set; }

    [ObservableProperty]
    public partial string? ReqCategory { get; set; }

    [ObservableProperty]
    public partial double ReqAmount { get; set; }

    [ObservableProperty]
    public partial string? ReqReason { get; set; }

    [ObservableProperty]
    public partial string? DecisionNote { get; set; }

    [ObservableProperty]
    public partial OptionItem? PayAccount { get; set; }

    // ---- batch ----
    [ObservableProperty]
    public partial PaymentBatchDto? SelectedBatch { get; set; }

    [ObservableProperty]
    public partial OptionItem? BatchAccount { get; set; }

    // ---- advance ----
    [ObservableProperty]
    public partial StaffAdvanceDto? SelectedAdvance { get; set; }

    [ObservableProperty]
    public partial string? AdvPerson { get; set; }

    [ObservableProperty]
    public partial double AdvAmount { get; set; }

    [ObservableProperty]
    public partial string? AdvPurpose { get; set; }

    [ObservableProperty]
    public partial OptionItem? AdvAccount { get; set; }

    [ObservableProperty]
    public partial double SettleExpenses { get; set; }

    [ObservableProperty]
    public partial double SettleReturned { get; set; }

    // ---- forecast ----
    [ObservableProperty]
    public partial CashForecastWeekDto? SelectedWeek { get; set; }

    [ObservableProperty]
    public partial string? ForecastText { get; set; }

    [ObservableProperty]
    public partial string? Message { get; set; }

    [ObservableProperty]
    public partial bool MessageIsError { get; set; }

    public void OnActivated()
    {
        OnPropertyChanged(nameof(CanApprove));
        OnPropertyChanged(nameof(CanManage));
        LoadCommand.Execute(null);
    }

    public void Go(int tab) => TabIndex = tab;

    partial void OnSelectedRequestChanged(RequestRow? value)
    {
        if (value is null)
        {
            return;
        }

        var r = value.Request;
        _requestId = r.Id;
        (ReqDate, ReqDue, ReqPayee, ReqCategory, ReqAmount, ReqReason) =
            (r.Date.ToDateTime(TimeOnly.MinValue), r.DueDate?.ToDateTime(TimeOnly.MinValue), r.Payee, r.Category, (double)r.Amount, r.Reason);
        ReqCostCentre = CostCentres.FirstOrDefault(c => c.Id == r.CostCentreId) ?? CostCentres.FirstOrDefault();
    }

    partial void OnSelectedWeekChanged(CashForecastWeekDto? value) => WeekItems.ReplaceAll(value?.Items ?? []);

    partial void OnSelectedAdvanceChanged(StaffAdvanceDto? value)
    {
        if (value is not null)
        {
            (SettleExpenses, SettleReturned) = ((double)value.Outstanding, 0);
        }
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            if (Accounts.Count == 0)
            {
                Accounts.ReplaceAll((await api.GetAsync<List<MoneyAccountDto>>(TreasuryApi.Accounts).ConfigureAwait(true) ?? []).Where(a => a.Kind != 3)
                    .Select(a => new OptionItem(a.Id, a.Name)));
                PayAccount ??= Accounts.FirstOrDefault();
                BatchAccount ??= Accounts.FirstOrDefault();
                AdvAccount ??= Accounts.FirstOrDefault();
                CostCentres.ReplaceAll([OptionItem.None(), .. (await api.GetAsync<List<CostCentreDto>>(CostCentreApi.Centres).ConfigureAwait(true) ?? [])
                    .Where(c => c.IsActive).Select(c => new OptionItem(c.Id, $"{c.Code} {c.Name}"))]);
            }

            Requests.ReplaceAll((await api.GetAsync<List<PaymentRequestDto>>(PaymentsApi.Requests).ConfigureAwait(true) ?? [])
                .Select(r => new RequestRow(r, T["PayReqStatus_" + r.Status.ToString(CultureInfo.InvariantCulture)])));
            Batches.ReplaceAll(await api.GetAsync<List<PaymentBatchDto>>(PaymentsApi.Batches).ConfigureAwait(true) ?? []);
            Advances.ReplaceAll(await api.GetAsync<List<StaffAdvanceDto>>(PaymentsApi.Advances).ConfigureAwait(true) ?? []);
            var forecast = await api.GetAsync<CashForecastDto>($"{CashForecastApi.Forecast}?weeks=8").ConfigureAwait(true);
            if (forecast is not null)
            {
                Weeks.ReplaceAll(forecast.Weeks);
                ForecastText = string.Format(T.Culture, T["Forecast_Summary"], PosViewModel.Money(forecast.MoneyNow), forecast.Weeks.Count(w => w.Alert));
            }
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private void NewRequest()
    {
        (_requestId, SelectedRequest) = (null, null);
        (ReqDate, ReqDue, ReqPayee, ReqCategory, ReqAmount, ReqReason) = (DateTime.Today, null, null, null, 0, null);
        ReqCostCentre = CostCentres.FirstOrDefault();
    }

    [RelayCommand]
    private async Task SaveRequestAsync()
    {
        var body = new SavePaymentRequestRequest(DateOnly.FromDateTime(ReqDate), ReqDue is { } d ? DateOnly.FromDateTime(d) : null, ReqPayee ?? string.Empty, ReqCategory,
            (decimal)ReqAmount, ReqReason, null, ReqCostCentre?.Id);
        if (await SendAsync(_requestId is null ? HttpMethod.Post : HttpMethod.Put, _requestId is { } id ? PaymentsApi.Request(id) : PaymentsApi.Requests, body).ConfigureAwait(true)
            is { Success: true, Id: { } newId })
        {
            _requestId = newId;
            await LoadAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private Task SubmitAsync() => Act(id => PaymentsApi.Submit(id), new { });

    [RelayCommand]
    private Task ApproveAsync() => Act(id => PaymentsApi.Decide(id), new DecisionRequest(true, DecisionNote));

    [RelayCommand]
    private Task RejectAsync() => Act(id => PaymentsApi.Decide(id), new DecisionRequest(false, DecisionNote));

    [RelayCommand]
    private Task CancelRequestAsync() => Act(id => PaymentsApi.CancelRequest(id), new { });

    [RelayCommand]
    private Task PayRequestAsync() => PayAccount?.Id is { } account ? Act(id => PaymentsApi.PayRequest(id), new PayRequestRequest(account, null)) : Task.CompletedTask;

    /// <summary>Payment voucher (#64) of the selected paid request.</summary>
    [RelayCommand]
    private async Task PrintVoucherAsync()
    {
        if (SelectedRequest?.Request.MovementId is not { } movement)
        {
            Show(T["PayReq_NotPaid"], error: true);
            return;
        }

        if (await Printing.DocumentPreview.ShowAsync(api, PaymentsApi.Voucher(movement), "PayReq_Voucher", ErpPos.Settings.Contracts.PrintSlots.Accounting).ConfigureAwait(true) is { } error)
        {
            Show(error, error: true);
        }
    }

    private async Task Act(Func<Guid, string> route, object body)
    {
        if (_requestId is { } id && await SendAsync(HttpMethod.Post, route(id), body).ConfigureAwait(true) is { Success: true })
        {
            DecisionNote = null;
            await LoadAsync().ConfigureAwait(true);
        }
    }

    /// <summary>A batch of every approved request not yet in a batch.</summary>
    [RelayCommand]
    private async Task CreateBatchAsync()
    {
        var ids = Requests.Where(r => r.Request.Status == 2 && r.Request.Batch is null).Select(r => r.Request.Id).ToList();
        if (ids.Count == 0 || BatchAccount?.Id is not { } account)
        {
            Show(T["Batch_NothingApproved"], error: true);
            return;
        }

        if (await SendAsync(HttpMethod.Post, PaymentsApi.Batches, new CreateBatchRequest(DateOnly.FromDateTime(DateTime.Today), account, ids, null)).ConfigureAwait(true)
            is { Success: true })
        {
            await LoadAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private Task ApproveBatchAsync() => BatchAct(id => PaymentsApi.ApproveBatch(id));

    [RelayCommand]
    private Task PayBatchAsync() => BatchAct(id => PaymentsApi.PayBatch(id));

    [RelayCommand]
    private Task CancelBatchAsync() => BatchAct(id => PaymentsApi.CancelBatch(id));

    private async Task BatchAct(Func<Guid, string> route)
    {
        if (SelectedBatch is { } b && await SendAsync(HttpMethod.Post, route(b.Id), new { }).ConfigureAwait(true) is { Success: true })
        {
            await LoadAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task PayAdvanceAsync()
    {
        if (AdvAccount?.Id is not { } account)
        {
            return;
        }

        if (await SendAsync(HttpMethod.Post, PaymentsApi.Advances, new CreateAdvanceRequest(DateOnly.FromDateTime(DateTime.Today), AdvPerson ?? string.Empty, null,
                (decimal)AdvAmount, account, AdvPurpose)).ConfigureAwait(true) is { Success: true })
        {
            (AdvPerson, AdvAmount, AdvPurpose) = (null, 0, null);
            await LoadAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task SettleAsync()
    {
        if (SelectedAdvance is { } a && await SendAsync(HttpMethod.Post, PaymentsApi.Settle(a.Id), new SettleAdvanceRequest(DateOnly.FromDateTime(DateTime.Today),
                (decimal)SettleExpenses, (decimal)SettleReturned, AdvAccount?.Id, null)).ConfigureAwait(true) is { Success: true })
        {
            await LoadAsync().ConfigureAwait(true);
        }
    }

    private async Task<TreasuryResult?> SendAsync(HttpMethod method, string route, object body)
    {
        try
        {
            var r = await api.SendJsonAsync<TreasuryResult>(method, route, body).ConfigureAwait(true);
            Show(r is { Success: true } ? T["Users_Saved"] + (r.Number is { } n ? $" ({n})" : string.Empty) : r?.ErrorMessage ?? T["Common_Error"], r is not { Success: true });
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

public sealed record RequestRow(PaymentRequestDto Request, string Status);

public partial class PaymentsView
{
    public PaymentsView() => InitializeComponent();
}
