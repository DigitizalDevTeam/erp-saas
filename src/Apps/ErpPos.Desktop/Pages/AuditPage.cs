using System.Collections.ObjectModel;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;
using ErpPos.Platform.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>
/// Audit log (AUDIT E3): who did what, when, on which PC, with old and new values. Read-only;
/// needs the "audit.view" permission.
/// </summary>
public sealed partial class AuditViewModel(IdentityApi api) : ObservableObject, IPageActivated
{
    private const int PageSize = 100;

    public ObservableCollection<AuditRow> Items { get; } = [];

    /// <summary>Module filter; the empty code means all modules.</summary>
    public IReadOnlyList<AuditModuleOption> Modules { get; } =
        [new(string.Empty), new("identity"), new("settings"), new("platform")];

    [ObservableProperty]
    public partial AuditModuleOption? SelectedModule { get; set; }

    [ObservableProperty]
    public partial DateTime? FromDate { get; set; } = DateTime.Today.AddDays(-7);

    [ObservableProperty]
    public partial DateTime? ToDate { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial string? SearchText { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLoadMore), nameof(CountText))]
    public partial int Total { get; set; }

    [ObservableProperty]
    public partial AuditRow? SelectedRow { get; set; }

    [ObservableProperty]
    public partial string? Message { get; set; }

    public bool CanLoadMore => Items.Count < Total;

    public string CountText => string.Format(LocalizationManager.Instance.Culture, LocalizationManager.Instance["Audit_Count"], Items.Count, Total);

    public void OnActivated()
    {
        SelectedModule ??= Modules[0];
        SearchCommand.Execute(null);
    }

    [RelayCommand]
    private Task SearchAsync() => LoadAsync(reset: true);

    [RelayCommand]
    private Task LoadMoreAsync() => LoadAsync(reset: false);

    private async Task LoadAsync(bool reset)
    {
        if (reset)
        {
            Items.Clear();
        }

        // Dates are whole local days; the server works in UTC with an exclusive end.
        var query = new List<string> { $"skip={Items.Count}", $"take={PageSize}" };
        if (FromDate is { } from)
        {
            query.Add("fromUtc=" + Uri.EscapeDataString(from.Date.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture)));
        }

        if (ToDate is { } to)
        {
            query.Add("toUtc=" + Uri.EscapeDataString(to.Date.AddDays(1).ToUniversalTime().ToString("o", CultureInfo.InvariantCulture)));
        }

        if (SelectedModule is { Code.Length: > 0 } module)
        {
            query.Add("module=" + Uri.EscapeDataString(module.Code));
        }

        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            query.Add("text=" + Uri.EscapeDataString(SearchText.Trim()));
        }

        try
        {
            var page = await api.GetAsync<AuditPage>(PlatformApi.Audit + "?" + string.Join('&', query)).ConfigureAwait(true);
            page?.Items.ToList().ForEach(i => Items.Add(new AuditRow(i)));
            Total = page?.Total ?? 0;
            Message = null;
        }
        catch (HttpRequestException)
        {
            Message = LocalizationManager.Instance["Server_Unreachable"];
        }

        OnPropertyChanged(nameof(CanLoadMore));
        OnPropertyChanged(nameof(CountText));
    }
}

public sealed record AuditModuleOption(string Code)
{
    public string Key => Code.Length == 0 ? "Audit_AllModules" : "AuditModule_" + Code;
}

/// <summary>One audit line, translated for the screen.</summary>
public sealed class AuditRow(AuditEntryDto dto)
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public string When { get; } = dto.AtUtc.ToLocalTime().ToString("g", LocalizationManager.Instance.Culture);

    public string User { get; } = dto.UserName ?? LocalizationManager.Instance["Audit_System"];

    public string Module { get; } = Translate("AuditModule_" + dto.Module, dto.Module);

    public string Action { get; } = Translate("AuditAction_" + dto.Action.Replace('.', '_'), dto.Action);

    public string Record { get; } = dto.EntityType is null ? string.Empty : Translate("Entity_" + dto.EntityType, dto.EntityType);

    public string? Summary { get; } = dto.Summary;

    /// <summary>Old / new values as readable, indented JSON.</summary>
    public string Details { get; } = Pretty(dto.Details);

    private static string Translate(string key, string fallback)
    {
        var text = LocalizationManager.Instance[key];
        return text.StartsWith('[') ? fallback : text;
    }

    private static string Pretty(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return string.Empty;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            return JsonSerializer.Serialize(doc.RootElement, Indented);
        }
        catch (JsonException)
        {
            return json;
        }
    }
}

public partial class AuditView
{
    public AuditView() => InitializeComponent();
}
