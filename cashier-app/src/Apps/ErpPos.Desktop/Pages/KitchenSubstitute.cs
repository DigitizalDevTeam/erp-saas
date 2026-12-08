using System.Collections.ObjectModel;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Inventory.Contracts;
using ErpPos.Sales.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>
/// Ingredient substitute on the production screen (erp-saas): the cook picks the missing ingredient of a dish and
/// what is used instead; stock and the dish's cost follow, and the waiter sees "→ substitute" on the line.
/// </summary>
public sealed partial class KitchenViewModel
{
    private KitchenLine? _subLine;

    public ObservableCollection<SubIngredient> SubIngredients { get; } = [];

    public ObservableCollection<ProductSummary> SubProducts { get; } = [];

    [ObservableProperty]
    public partial bool IsSubstituting { get; set; }

    [ObservableProperty]
    public partial string? SubstituteTitle { get; set; }

    [ObservableProperty]
    public partial SubIngredient? SubFrom { get; set; }

    [ObservableProperty]
    public partial ProductSummary? SubTo { get; set; }

    [ObservableProperty]
    public partial double SubQty { get; set; }

    partial void OnSubFromChanged(SubIngredient? value) => SubQty = (double)(value?.Item.Qty ?? 0);

    [RelayCommand]
    private async Task StartSubstituteAsync(KitchenLine? line)
    {
        if (line is null)
        {
            return;
        }

        try
        {
            var used = await api.GetAsync<List<IssuedStockDto>>(RestaurantApi.LineIngredients(line.Line.LineId)).ConfigureAwait(true) ?? [];
            if (used.Count == 0)
            {
                Message = LocalizationManager.Instance["Kds_SubNothing"];
                return;
            }

            if (SubProducts.Count == 0)
            {
                SubProducts.ReplaceAll((await api.GetAsync<List<ProductSummary>>(InventoryApi.Products).ConfigureAwait(true) ?? [])
                    .Where(p => p.IsActive && p.TrackStock).OrderBy(p => p.Name));
            }

            _subLine = line;
            SubstituteTitle = line.Text;
            SubIngredients.ReplaceAll(used.Select(u => new SubIngredient(u)));
            SubFrom = SubIngredients[0];
            SubTo = null;
            IsSubstituting = true;
        }
        catch (HttpRequestException)
        {
            Message = LocalizationManager.Instance["Server_Unreachable"];
        }
    }

    [RelayCommand]
    private void CancelSubstitute() => IsSubstituting = false;

    [RelayCommand]
    private async Task ConfirmSubstituteAsync()
    {
        if (_subLine is null || SubFrom is null || SubTo is null || SubQty <= 0)
        {
            return;
        }

        try
        {
            var r = await api.SendJsonAsync<RestaurantResult>(HttpMethod.Post, RestaurantApi.Substitute(_subLine.Line.LineId),
                new SubstituteRequest(SubFrom.Item.ProductId, SubTo.Id, (decimal)SubQty)).ConfigureAwait(true);
            if (r is not { Success: true })
            {
                Message = r?.ErrorMessage ?? LocalizationManager.Instance["Common_Error"];
                return;
            }

            IsSubstituting = false;
            Message = null;
            await LoadAsync().ConfigureAwait(true);
        }
        catch (HttpRequestException)
        {
            Message = LocalizationManager.Instance["Server_Unreachable"];
        }
    }
}

public sealed record SubIngredient(IssuedStockDto Item)
{
    public string Label => $"{Item.Name}  ({Item.Qty.ToString("0.###", LocalizationManager.Instance.Culture)} {Item.Unit})";
}
