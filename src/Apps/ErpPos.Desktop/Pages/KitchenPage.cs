using System.Collections.ObjectModel;
using System.Net.Http;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;
using ErpPos.Sales.Contracts;
using Wpf.Ui.Controls;

namespace ErpPos.Desktop.Pages;

/// <summary>
/// Kitchen / bar production screen (erp-saas <c>pos-production</c>, PLAN §3.2a): the lines sent from the
/// tables, oldest first, grouped per order, with a timer against the prep time. Tap Start, then Ready;
/// the waiter's POS shows "ready" at once. Refreshes every few seconds (erp-saas reloaded every 60 s).
/// </summary>
public sealed partial class KitchenViewModel(IdentityApi api) : ObservableObject
{
    private readonly HashSet<Guid> _seen = [];
    private System.Windows.Threading.DispatcherTimer? _timer;
    private bool _first = true;

    public ObservableCollection<KitchenCard> Cards { get; } = [];

    public IReadOnlyList<OptionItem> Zones { get; } = [new(null, "Kds_All", 0), new(null, "Kds_Kitchen", 1), new(null, "Kds_Bar", 2)];

    [ObservableProperty]
    public partial OptionItem? Zone { get; set; }

    [ObservableProperty]
    public partial bool Sound { get; set; } = true;

    [ObservableProperty]
    public partial string Clock { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? Message { get; set; }

    [ObservableProperty]
    public partial bool IsEmpty { get; set; }

    public void Start()
    {
        Zone ??= Zones[1];
        if (_timer is null)
        {
            _timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _timer.Tick += async (_, _) => await LoadAsync().ConfigureAwait(true);
        }

        _timer.Start();
        LoadCommand.Execute(null);
    }

    public void Stop() => _timer?.Stop();

    partial void OnZoneChanged(OptionItem? value)
    {
        _seen.Clear(); // a new zone: what is already there doesn't ring
        _first = true;
        LoadCommand.Execute(null);
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        Clock = DateTime.Now.ToString("HH:mm", LocalizationManager.Instance.Culture);
        try
        {
            var lines = await api.GetAsync<List<ProductionLineDto>>($"{RestaurantApi.Production}?zone={Zone?.Value ?? 0}").ConfigureAwait(true) ?? [];
            var fresh = lines.Where(l => _seen.Add(l.LineId)).ToList();
            if (fresh.Count > 0 && !_first && Sound)
            {
                System.Media.SystemSounds.Exclamation.Play();
            }

            _first = false;
            Cards.ReplaceAll(lines.GroupBy(l => l.OrderId).Select(g => new KitchenCard(g.ToList())).OrderBy(c => c.SentAtUtc));
            IsEmpty = Cards.Count == 0;
            Message = null;
        }
        catch (HttpRequestException)
        {
            Message = LocalizationManager.Instance["Server_Unreachable"];
        }
    }

    [RelayCommand]
    private Task StartLineAsync(KitchenLine? line) => SetAsync(line, 1);

    [RelayCommand]
    private Task ReadyLineAsync(KitchenLine? line) => SetAsync(line, 2);

    [RelayCommand]
    private Task BackLineAsync(KitchenLine? line) => SetAsync(line, line?.Line.Status == 2 ? 1 : 0);

    [RelayCommand]
    private async Task ReadyAllAsync(KitchenCard? card)
    {
        if (card is null)
        {
            return;
        }

        foreach (var l in card.Lines.Where(l => l.Line.Status < 2))
        {
            await api.SendJsonAsync<RestaurantResult>(HttpMethod.Post, RestaurantApi.LineStatus(l.Line.LineId), new LineStatusRequest(2)).ConfigureAwait(true);
        }

        await LoadAsync().ConfigureAwait(true);
    }

    private async Task SetAsync(KitchenLine? line, int status)
    {
        if (line is null)
        {
            return;
        }

        try
        {
            await api.SendJsonAsync<RestaurantResult>(HttpMethod.Post, RestaurantApi.LineStatus(line.Line.LineId), new LineStatusRequest(status)).ConfigureAwait(true);
            await LoadAsync().ConfigureAwait(true);
        }
        catch (HttpRequestException)
        {
            Message = LocalizationManager.Instance["Server_Unreachable"];
        }
    }
}

/// <summary>One order on the kitchen screen.</summary>
public sealed class KitchenCard(IReadOnlyList<ProductionLineDto> lines)
{
    public IReadOnlyList<KitchenLine> Lines { get; } = lines.Select(l => new KitchenLine(l)).ToList();

    public DateTime SentAtUtc { get; } = lines.Min(l => l.SentAtUtc);

    public string Title => $"{lines[0].Table ?? LocalizationManager.Instance["Rest_Type_" + lines[0].OrderType]}  ·  #{lines[0].OrderNumber}";

    public string Info => $"{lines[0].Waiter}  ·  {(int)(DateTime.UtcNow - SentAtUtc).TotalMinutes} min";

    /// <summary>Some line is past its prep time.</summary>
    public bool IsLate => Lines.Any(l => l.IsLate);
}

public sealed class KitchenLine(ProductionLineDto line)
{
    public ProductionLineDto Line { get; } = line;

    public string Text => $"{Line.Qty.ToString("0.###", LocalizationManager.Instance.Culture)} × {Line.Description}";

    public string? Note => Line.Note is { } n ? $"» {n}" : null;

    public int Minutes => (int)(DateTime.UtcNow - Line.SentAtUtc).TotalMinutes;

    public bool IsLate => Line.Status < 2 && Minutes > Line.PrepMinutes;

    public string Timer => $"{Minutes} / {Line.PrepMinutes} min";

    public string Zone => LocalizationManager.Instance[Line.Zone == 2 ? "Kds_Bar" : "Kds_Kitchen"];

    public bool CanStart => Line.Status == 0;

    public bool CanReady => Line.Status < 2;

    public bool IsReady => Line.Status == 2;
}

/// <summary>Menu entry "Kitchen screen": opens the full-screen production window on this PC.</summary>
public sealed partial class KitchenLauncherViewModel(KitchenWindowService kitchen) : ObservableObject, IPageActivated
{
    public void OnActivated()
    {
    }

    [RelayCommand]
    private void Open() => kitchen.Open();
}

public sealed class KitchenWindowService
{
    private readonly KitchenViewModel _vm;
    private KitchenWindow? _window;

    public KitchenWindowService(KitchenViewModel vm, IdentityApi api)
    {
        _vm = vm;
        api.SessionChanged += (_, _) =>
        {
            if (api.Session is null)
            {
                _window?.Close();
            }
        };
    }

    public void Open()
    {
        if (_window is not null)
        {
            _window.WindowState = WindowState.Maximized;
            _window.Activate();
            return;
        }

        _window = new KitchenWindow(_vm) { ShowActivated = Application.Current.MainWindow?.IsActive ?? true };
        _window.Closed += (_, _) =>
        {
            _vm.Stop();
            _window = null;
        };
        _vm.Start();
        _window.Show();
    }
}

public partial class KitchenWindow : FluentWindow
{
    public KitchenWindow(KitchenViewModel vm)
    {
        DataContext = vm;
        InitializeComponent();
    }
}

public partial class KitchenLauncherView
{
    public KitchenLauncherView() => InitializeComponent();
}
