using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.DependencyInjection;

namespace ErpPos.Desktop.Shell;

/// <summary>Holds the page shown in the main window. Pages are view models; XAML data templates pick their view.</summary>
public sealed partial class ShellViewModel(IServiceProvider services) : ObservableObject
{
    [ObservableProperty]
    public partial object? CurrentPage { get; set; }

    public T Navigate<T>()
        where T : notnull
    {
        var page = services.GetRequiredService<T>();
        CurrentPage = page;
        if (page is IPageActivated activated)
        {
            activated.OnActivated();
        }

        return page;
    }
}

/// <summary>Pages that load data when shown.</summary>
public interface IPageActivated
{
    void OnActivated();
}
