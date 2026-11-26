using System.Collections.ObjectModel;

namespace ErpPos.Desktop.Pages;

/// <summary>Helpers for the lists the screens bind to.</summary>
public static class CollectionExtensions
{
    /// <summary>
    /// Replaces the contents in one go. Callers fetch first and replace after, so two loads that overlap
    /// (a filter change while the page is still loading) can't both append and show rows twice.
    /// </summary>
    public static void ReplaceAll<T>(this ObservableCollection<T> list, IEnumerable<T>? items)
    {
        ArgumentNullException.ThrowIfNull(list);
        list.Clear();
        foreach (var item in items ?? [])
        {
            list.Add(item);
        }
    }
}
