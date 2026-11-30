using System.Collections.ObjectModel;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;
using ErpPos.Inventory.Contracts;
using ErpPos.Settings.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>Print barcode labels for several products at once (erp-saas "Print Barcode").</summary>
public sealed partial class PrintBarcodeViewModel(IdentityApi api) : ObservableObject, IPageActivated
{
    private const int MaxLabels = 1000;

    private static LocalizationManager T => LocalizationManager.Instance;

    public ObservableCollection<ProductSummary> Products { get; } = [];

    public ObservableCollection<LabelRow> Labels { get; } = [];

    [ObservableProperty]
    public partial ProductSummary? Product { get; set; }

    [ObservableProperty]
    public partial double Copies { get; set; } = 1;

    [ObservableProperty]
    public partial string? TotalText { get; set; }

    [ObservableProperty]
    public partial string? Message { get; set; }

    [ObservableProperty]
    public partial bool MessageIsError { get; set; }

    public async void OnActivated()
    {
        if (Products.Count > 0)
        {
            return;
        }

        try
        {
            Products.ReplaceAll((await api.GetAsync<List<ProductSummary>>(InventoryApi.Products).ConfigureAwait(true) ?? [])
                .Where(p => p.IsActive && p.Kind != 1).OrderBy(p => p.Name));
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private void Add()
    {
        if (Product is not { } p)
        {
            return;
        }

        var copies = Math.Clamp((int)Copies, 1, 500);
        if (Labels.FirstOrDefault(l => l.Product.Id == p.Id) is { } row)
        {
            row.Copies += copies;
        }
        else
        {
            Labels.Add(new LabelRow(p) { Copies = copies });
        }

        Product = null;
        Total();
    }

    [RelayCommand]
    private void Remove(LabelRow? row)
    {
        if (row is not null)
        {
            Labels.Remove(row);
            Total();
        }
    }

    [RelayCommand]
    private void Clear()
    {
        Labels.Clear();
        Total();
    }

    [RelayCommand]
    private async Task PrintAsync()
    {
        var lines = Labels.Where(l => l.Copies > 0).Select(l => new LabelLine(l.Product.Id, null, (int)l.Copies)).ToList();
        if (lines.Count == 0)
        {
            Show(T["Barcode_Empty"], error: true);
            return;
        }

        if (lines.Sum(l => l.Copies) > MaxLabels)
        {
            Show(string.Format(T.Culture, T["Print_TooManyLabels"], MaxLabels), error: true);
            return;
        }

        if (await Printing.DocumentPreview.ShowAsync(api, InventoryPrintApi.Labels, new PrintLabelsRequest(lines), "Print_Labels", PrintSlots.Labels).ConfigureAwait(true)
            is { } error)
        {
            Show(error, error: true);
        }
    }

    private void Total() => TotalText = string.Format(T.Culture, T["Barcode_Total"], Labels.Count, Labels.Sum(l => (int)l.Copies));

    private void Show(string text, bool error) => (Message, MessageIsError) = (text, error);
}

public sealed partial class LabelRow(ProductSummary product) : ObservableObject
{
    public ProductSummary Product { get; } = product;

    [ObservableProperty]
    public partial double Copies { get; set; } = 1;
}

public partial class PrintBarcodeView
{
    public PrintBarcodeView() => InitializeComponent();
}
