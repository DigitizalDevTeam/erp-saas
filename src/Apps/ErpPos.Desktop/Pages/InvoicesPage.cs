using System.Collections.ObjectModel;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;
using ErpPos.Identity.Contracts;
using ErpPos.Sales.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>Invoices issued from POS documents (FT / FR) with re-print, and the POS audit (voids, returns, approvals).</summary>
public sealed partial class InvoicesViewModel(IdentityApi api) : ObservableObject, IPageActivated
{
    private static LocalizationManager T => LocalizationManager.Instance;

    public ObservableCollection<InvoiceRow> Invoices { get; } = [];

    public ObservableCollection<PosAuditRow> Audit { get; } = [];

    public bool CanAudit => api.PermissionLevel(SalesPermissions.DayClose) != PermissionMode.None || api.PermissionLevel(SalesPermissions.ShiftClose) != PermissionMode.None;

    [ObservableProperty]
    public partial DateTime From { get; set; } = DateTime.Today.AddDays(-30);

    [ObservableProperty]
    public partial DateTime To { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial string? Search { get; set; }

    [ObservableProperty]
    public partial DateTime AuditFrom { get; set; } = DateTime.Today.AddDays(-7);

    [ObservableProperty]
    public partial DateTime AuditTo { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial string? Message { get; set; }

    [ObservableProperty]
    public partial bool MessageIsError { get; set; }

    public void OnActivated()
    {
        OnPropertyChanged(nameof(CanAudit));
        LoadCommand.Execute(null);
        if (CanAudit)
        {
            LoadAuditCommand.Execute(null);
        }
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            var q = string.IsNullOrWhiteSpace(Search) ? string.Empty : "&q=" + Uri.EscapeDataString(Search.Trim());
            var list = await api.GetAsync<List<InvoiceDto>>($"{InvoiceApi.Invoices}?from={From:yyyy-MM-dd}&to={To:yyyy-MM-dd}{q}").ConfigureAwait(true) ?? [];
            Invoices.ReplaceAll(list.Select(i => new InvoiceRow(i.Id, i.Number, i.Date.ToString("d", T.Culture), T["InvKind_" + i.Kind], i.SaleNumber, i.CustomerName,
                i.CustomerTaxNumber ?? string.Empty, PosViewModel.Money(i.Total), T["InvStatus_" + i.Status])));
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private async Task PrintAsync(InvoiceRow? row)
    {
        if (row is not null && await Printing.DocumentPreview.ShowAsync(api, InvoiceApi.Print(row.Id) + "?copy=true", "Inv_Title",
                ErpPos.Settings.Contracts.PrintSlots.Sales).ConfigureAwait(true) is { } error)
        {
            Show(error, error: true);
        }
    }

    [RelayCommand]
    private async Task LoadAuditAsync()
    {
        try
        {
            var rows = await api.GetAsync<List<PosAuditRowDto>>(InvoiceApi.PosAuditQuery(DateOnly.FromDateTime(AuditFrom), DateOnly.FromDateTime(AuditTo)))
                .ConfigureAwait(true) ?? [];
            Audit.ReplaceAll(rows.Select(r => new PosAuditRow(r.AtUtc.ToLocalTime().ToString("g", T.Culture), T["PosAudit_" + r.Kind], r.Number, r.Till,
                PosViewModel.Money(r.Amount), r.Reason ?? string.Empty, r.User ?? string.Empty, r.Approver ?? string.Empty)));
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    private void Show(string text, bool error) => (Message, MessageIsError) = (text, error);
}

public sealed record InvoiceRow(Guid Id, string Number, string Date, string Kind, string Sale, string Customer, string TaxNumber, string Total, string Status);

public sealed record PosAuditRow(string When, string Kind, string Number, string Till, string Amount, string Reason, string User, string Approver);

public partial class InvoicesView
{
    public InvoicesView() => InitializeComponent();
}
