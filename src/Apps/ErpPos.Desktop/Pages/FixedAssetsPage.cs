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
using ErpPos.Settings.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>
/// Fixed assets (erp-saas Fixed Assets): the register (acquire, transfer, maintenance, verification, dispose,
/// with the depreciation schedule and the history), monthly depreciation runs, categories and locations.
/// </summary>
public sealed partial class FixedAssetsViewModel(IdentityApi api) : ObservableObject, IPageActivated, INavTarget
{
    private static LocalizationManager T => LocalizationManager.Instance;

    public ObservableCollection<AssetRow> Assets { get; } = [];

    public ObservableCollection<AssetScheduleRowDto> Schedule { get; } = [];

    public ObservableCollection<EventRow> Events { get; } = [];

    public ObservableCollection<AssetCategoryDto> Categories { get; } = [];

    public ObservableCollection<OptionItem> Locations { get; } = [];

    public ObservableCollection<AssetLocationDto> LocationRows { get; } = [];

    public ObservableCollection<DepreciationRunDto> Runs { get; } = [];

    public ObservableCollection<OptionItem> Accounts { get; } = [];

    /// <summary>Accounts that pay / receive (class 1 money, 42x suppliers).</summary>
    public ObservableCollection<OptionItem> MoneyAccounts { get; } = [];

    public IReadOnlyList<OptionItem> StatusFilters { get; } =
        [new(null, "Asset_AllStatus", -1), new(null, "AssetStatus_0", 0), new(null, "AssetStatus_1", 1), new(null, "AssetStatus_2", 2)];

    public IReadOnlyList<OptionItem> EventKinds { get; } = [new(null, "AssetEvent_0", 0), new(null, "AssetEvent_1", 1), new(null, "AssetEvent_2", 2)];

    public bool CanManage => api.PermissionLevel(AssetPermissions.Manage) != PermissionMode.None;

    [ObservableProperty]
    public partial int TabIndex { get; set; }

    [ObservableProperty]
    public partial string? Search { get; set; }

    [ObservableProperty]
    public partial OptionItem? StatusFilter { get; set; }

    [ObservableProperty]
    public partial AssetRow? Selected { get; set; }

    // ---- asset form ----
    private Guid? _id;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDraft), nameof(IsActive), nameof(StatusText))]
    public partial int Status { get; set; }

    public bool IsDraft => Status == 0;

    public bool IsActive => Status == 1;

    public string StatusText => _id is null ? T["Asset_New"] : T["AssetStatus_" + Status.ToString(CultureInfo.InvariantCulture)];

    [ObservableProperty]
    public partial string? Number { get; set; }

    [ObservableProperty]
    public partial string? Name { get; set; }

    [ObservableProperty]
    public partial AssetCategoryDto? Category { get; set; }

    [ObservableProperty]
    public partial string? SerialNo { get; set; }

    [ObservableProperty]
    public partial OptionItem? Location { get; set; }

    [ObservableProperty]
    public partial DateTime AcquiredOn { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial double Cost { get; set; }

    [ObservableProperty]
    public partial double Residual { get; set; }

    [ObservableProperty]
    public partial double LifeMonths { get; set; }

    [ObservableProperty]
    public partial string? Note { get; set; }

    [ObservableProperty]
    public partial string? ValuesText { get; set; }

    // ---- actions ----
    [ObservableProperty]
    public partial OptionItem? CreditAccount { get; set; }

    [ObservableProperty]
    public partial OptionItem? EventKind { get; set; }

    [ObservableProperty]
    public partial DateTime EventDate { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial OptionItem? EventLocation { get; set; }

    [ObservableProperty]
    public partial double EventCost { get; set; }

    [ObservableProperty]
    public partial string? EventNote { get; set; }

    [ObservableProperty]
    public partial DateTime DisposeDate { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial double DisposeAmount { get; set; }

    [ObservableProperty]
    public partial OptionItem? ReceiveAccount { get; set; }

    // ---- depreciation ----
    [ObservableProperty]
    public partial DateTime RunMonth { get; set; } = new(DateTime.Today.Year, DateTime.Today.Month, 1);

    // ---- category / location forms ----
    private Guid? _categoryId;

    [ObservableProperty]
    public partial AssetCategoryDto? SelectedCategory { get; set; }

    [ObservableProperty]
    public partial string? CatCode { get; set; }

    [ObservableProperty]
    public partial string? CatName { get; set; }

    [ObservableProperty]
    public partial OptionItem? CatAsset { get; set; }

    [ObservableProperty]
    public partial OptionItem? CatAccumulated { get; set; }

    [ObservableProperty]
    public partial OptionItem? CatDepreciation { get; set; }

    [ObservableProperty]
    public partial double CatLife { get; set; } = 60;

    [ObservableProperty]
    public partial double CatResidual { get; set; }

    [ObservableProperty]
    public partial bool CatActive { get; set; } = true;

    private Guid? _locationId;

    [ObservableProperty]
    public partial AssetLocationDto? SelectedLocation { get; set; }

    [ObservableProperty]
    public partial string? LocName { get; set; }

    [ObservableProperty]
    public partial string? Message { get; set; }

    [ObservableProperty]
    public partial bool MessageIsError { get; set; }

    public void OnActivated()
    {
        OnPropertyChanged(nameof(CanManage));
        StatusFilter ??= StatusFilters[0];
        EventKind ??= EventKinds[0];
        LoadCommand.Execute(null);
    }

    public void Go(int tab) => TabIndex = tab;

    partial void OnStatusFilterChanged(OptionItem? value) => LoadCommand.Execute(null);

    partial void OnSelectedChanged(AssetRow? value)
    {
        if (value is not null)
        {
            _ = OpenAsync(value.Asset.Id);
        }
    }

    partial void OnCategoryChanged(AssetCategoryDto? value)
    {
        if (value is not null && IsDraft && LifeMonths <= 0)
        {
            LifeMonths = value.LifeMonths;
        }
    }

    partial void OnSelectedCategoryChanged(AssetCategoryDto? value)
    {
        if (value is null)
        {
            return;
        }

        _categoryId = value.Id;
        (CatCode, CatName, CatLife, CatResidual, CatActive) = (value.Code, value.Name, value.LifeMonths, (double)value.ResidualPct, value.IsActive);
        (CatAsset, CatAccumulated, CatDepreciation) = (Account(value.AssetAccountId), Account(value.AccumulatedAccountId), Account(value.DepreciationAccountId));
    }

    partial void OnSelectedLocationChanged(AssetLocationDto? value)
    {
        if (value is not null)
        {
            (_locationId, LocName) = (value.Id, value.Name);
        }
    }

    private OptionItem? Account(Guid id) => Accounts.FirstOrDefault(a => a.Id == id);

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            if (Accounts.Count == 0)
            {
                var accounts = (await api.GetAsync<List<LedgerAccountDto>>(AccountingApi.Accounts).ConfigureAwait(true) ?? []).Where(a => a.IsPostable && a.IsActive)
                    .OrderBy(a => a.Code, StringComparer.Ordinal).ToList();
                Accounts.ReplaceAll(accounts.Select(a => new OptionItem(a.Id, $"{a.Code} {a.Name}")));
                MoneyAccounts.ReplaceAll(accounts.Where(a => a.Code.StartsWith('1') || a.Code.StartsWith("42", StringComparison.Ordinal))
                    .Select(a => new OptionItem(a.Id, $"{a.Code} {a.Name}")));
                CreditAccount ??= MoneyAccounts.FirstOrDefault(a => a.Text.StartsWith("426", StringComparison.Ordinal));
                ReceiveAccount ??= MoneyAccounts.FirstOrDefault(a => a.Text.StartsWith("121", StringComparison.Ordinal));
            }

            Categories.ReplaceAll(await api.GetAsync<List<AssetCategoryDto>>(AssetApi.Categories).ConfigureAwait(true) ?? []);
            var locations = await api.GetAsync<List<AssetLocationDto>>(AssetApi.Locations).ConfigureAwait(true) ?? [];
            LocationRows.ReplaceAll(locations);
            Locations.ReplaceAll([OptionItem.None(), .. locations.Where(l => l.IsActive).Select(l => new OptionItem(l.Id, l.Name))]);
            Runs.ReplaceAll(await api.GetAsync<List<DepreciationRunDto>>(AssetApi.Runs).ConfigureAwait(true) ?? []);

            var query = StatusFilter is { Value: >= 0 } s ? $"?status={s.Value}" : "?";
            if (!string.IsNullOrWhiteSpace(Search))
            {
                query += "&q=" + Uri.EscapeDataString(Search.Trim());
            }

            var list = await api.GetAsync<List<AssetDto>>(AssetApi.Assets + query).ConfigureAwait(true) ?? [];
            Assets.ReplaceAll(list.Select(a => new AssetRow(a, T["AssetStatus_" + a.Status.ToString(CultureInfo.InvariantCulture)])));
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    private async Task OpenAsync(Guid id)
    {
        try
        {
            var d = await api.GetAsync<AssetDetailDto>(AssetApi.Asset(id)).ConfigureAwait(true);
            if (d is null)
            {
                return;
            }

            var a = d.Asset;
            _id = a.Id;
            (Number, Name, SerialNo, AcquiredOn, Cost, Residual, LifeMonths, Note) =
                (a.Number, a.Name, a.SerialNo, a.AcquiredOn.ToDateTime(TimeOnly.MinValue), (double)a.Cost, (double)a.ResidualValue, a.LifeMonths, a.Note);
            Category = Categories.FirstOrDefault(c => c.Id == a.CategoryId);
            Location = Locations.FirstOrDefault(l => l.Id == a.LocationId) ?? Locations.FirstOrDefault();
            ValuesText = string.Format(T.Culture, T["Asset_Values"], PosViewModel.Money(a.Monthly), PosViewModel.Money(a.Accumulated), PosViewModel.Money(a.BookValue));
            Schedule.ReplaceAll(d.Schedule);
            Events.ReplaceAll(d.Events.Select(e => new EventRow(e, T["AssetEvent_" + e.Kind.ToString(CultureInfo.InvariantCulture)])));
            Status = a.Status;
            OnPropertyChanged(nameof(StatusText));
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
        (Number, Name, SerialNo, AcquiredOn, Cost, Residual, LifeMonths, Note, ValuesText) = (null, null, null, DateTime.Today, 0, 0, 0, null, null);
        Category = Categories.FirstOrDefault(c => c.IsActive);
        Location = Locations.FirstOrDefault();
        Schedule.Clear();
        Events.Clear();
        Status = 0;
        OnPropertyChanged(nameof(StatusText));
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (Category is null)
        {
            Show(T["Asset_ChooseCategory"], error: true);
            return;
        }

        var request = new SaveAssetRequest(Name ?? string.Empty, Category.Id, SerialNo, Location?.Id, null, null, DateOnly.FromDateTime(AcquiredOn), (decimal)Cost,
            (decimal)Residual, (int)LifeMonths, Note);
        var r = await SendAsync(_id is null ? HttpMethod.Post : HttpMethod.Put, _id is { } id ? AssetApi.Asset(id) : AssetApi.Assets, request).ConfigureAwait(true);
        if (r is { Success: true, Id: { } newId })
        {
            await AfterAsync(newId).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private Task AcquireAsync() => _id is { } id ? ActAsync(AssetApi.Acquire(id), new AcquireAssetRequest(CreditAccount?.Id)) : Task.CompletedTask;

    [RelayCommand]
    private Task AddEventAsync() => _id is { } id
        ? ActAsync(AssetApi.Events(id), new AssetEventRequest(EventKind?.Value ?? 0, DateOnly.FromDateTime(EventDate), EventLocation?.Id, null, (decimal)EventCost, EventNote))
        : Task.CompletedTask;

    [RelayCommand]
    private Task DisposeAssetAsync() => _id is { } id
        ? ActAsync(AssetApi.Dispose(id), new DisposeAssetRequest(DateOnly.FromDateTime(DisposeDate), (decimal)DisposeAmount, DisposeAmount > 0 ? ReceiveAccount?.Id : null, null))
        : Task.CompletedTask;

    [RelayCommand]
    private async Task RunDepreciationAsync()
    {
        var r = await SendAsync(HttpMethod.Post, AssetApi.Runs, new DepreciationRunRequest(DateOnly.FromDateTime(RunMonth))).ConfigureAwait(true);
        if (r is { Success: true })
        {
            Show(string.Format(T.Culture, T["Asset_RunDone"], RunMonth.ToString("MM/yyyy", T.Culture), r.Number), error: false);
            RunMonth = RunMonth.AddMonths(1);
            await LoadAsync().ConfigureAwait(true);
        }
    }

    // ---- prints and import ----

    [RelayCommand]
    private Task PrintRegisterAsync() => PreviewAsync($"{AssetApi.Register}?asOf={DateTime.Today:yyyy-MM-dd}", "Asset_PrintRegister", PrintSlots.Accounting);

    [RelayCommand]
    private Task PrintScheduleAsync() => _id is { } id ? PreviewAsync(AssetApi.SchedulePrint(id), "Asset_Schedule", PrintSlots.Accounting) : Task.CompletedTask;

    [RelayCommand]
    private Task PrintTagAsync() => _id is { } id ? PreviewAsync(AssetApi.Tag(id), "Asset_Tag", PrintSlots.Labels) : Task.CompletedTask;

    private async Task PreviewAsync(string route, string titleKey, string slot)
    {
        if (await Printing.DocumentPreview.ShowAsync(api, route, titleKey, slot).ConfigureAwait(true) is { } error)
        {
            Show(error, error: true);
        }
    }

    /// <summary>
    /// Imports existing assets from a CSV file (; or , separated, header row optional):
    /// name; category code; serial; location; acquired (yyyy-mm-dd); cost; residual; depreciation done; months left.
    /// </summary>
    [RelayCommand]
    private async Task ImportAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "CSV|*.csv;*.txt", Title = T["Asset_Import"] };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        var rows = new List<ImportAssetRow>();
        var skipped = 0;
        foreach (var line in await System.IO.File.ReadAllLinesAsync(dialog.FileName).ConfigureAwait(true))
        {
            var c = line.Split(line.Contains(';', StringComparison.Ordinal) ? ';' : ',').Select(x => x.Trim().Trim('"')).ToArray();
            static decimal D(string s) => decimal.TryParse(s.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : -1;
            if (c.Length < 9 || !DateOnly.TryParse(c[4], CultureInfo.InvariantCulture, out var acquired) || !int.TryParse(c[8], out var months))
            {
                skipped++; // the header row, or a line that can't be read
                continue;
            }

            rows.Add(new ImportAssetRow(c[0], c[1], c[2].Length == 0 ? null : c[2], c[3].Length == 0 ? null : c[3], acquired, D(c[5]), D(c[6]), D(c[7]), months));
        }

        try
        {
            var r = await api.SendJsonAsync<ImportAssetsResultDto>(HttpMethod.Post, AssetApi.Import, new ImportAssetsRequest(DateOnly.FromDateTime(DateTime.Today), rows))
                .ConfigureAwait(true);
            Show(r is null ? T["Common_Error"] : string.Format(T.Culture, T["Asset_Imported"], r.Imported, skipped) + (r.Errors.Count > 0 ? "\n" + string.Join("\n", r.Errors) : string.Empty),
                r is null || r.Errors.Count > 0);
            await LoadAsync().ConfigureAwait(true);
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private void NewCategory()
    {
        (_categoryId, SelectedCategory) = (null, null);
        (CatCode, CatName, CatLife, CatResidual, CatActive) = (null, null, 60, 0, true);
        (CatAsset, CatAccumulated, CatDepreciation) = (null, Accounts.FirstOrDefault(a => a.Text.StartsWith("382", StringComparison.Ordinal)),
            Accounts.FirstOrDefault(a => a.Text.StartsWith("662", StringComparison.Ordinal)));
    }

    [RelayCommand]
    private async Task SaveCategoryAsync()
    {
        if (CatAsset?.Id is not { } asset || CatAccumulated?.Id is not { } acc || CatDepreciation?.Id is not { } dep)
        {
            Show(T["Asset_CategoryAccounts"], error: true);
            return;
        }

        var request = new SaveAssetCategoryRequest(CatCode ?? string.Empty, CatName ?? string.Empty, asset, acc, dep, (int)CatLife, (decimal)CatResidual, CatActive);
        if (await SendAsync(_categoryId is null ? HttpMethod.Post : HttpMethod.Put, _categoryId is { } id ? AssetApi.Category(id) : AssetApi.Categories, request)
                .ConfigureAwait(true) is { Success: true })
        {
            await LoadAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private void NewLocation() => (_locationId, SelectedLocation, LocName) = (null, null, null);

    [RelayCommand]
    private async Task SaveLocationAsync()
    {
        var request = new SaveAssetLocationRequest(LocName ?? string.Empty, null, true);
        if (await SendAsync(_locationId is null ? HttpMethod.Post : HttpMethod.Put, _locationId is { } id ? AssetApi.Location(id) : AssetApi.Locations, request)
                .ConfigureAwait(true) is { Success: true })
        {
            await LoadAsync().ConfigureAwait(true);
        }
    }

    private async Task ActAsync(string route, object body)
    {
        if (await SendAsync(HttpMethod.Post, route, body).ConfigureAwait(true) is { Success: true } && _id is { } id)
        {
            await AfterAsync(id).ConfigureAwait(true);
        }
    }

    private async Task AfterAsync(Guid id)
    {
        await LoadAsync().ConfigureAwait(true);
        await OpenAsync(id).ConfigureAwait(true);
    }

    private async Task<AccountingResult?> SendAsync(HttpMethod method, string route, object body)
    {
        try
        {
            var r = await api.SendJsonAsync<AccountingResult>(method, route, body).ConfigureAwait(true);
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

public sealed record AssetRow(AssetDto Asset, string Status);

public sealed record EventRow(AssetEventDto Event, string Kind);

public partial class FixedAssetsView
{
    public FixedAssetsView() => InitializeComponent();
}
