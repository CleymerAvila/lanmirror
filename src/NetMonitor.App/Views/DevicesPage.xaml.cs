using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using NetMonitor.App.ViewModels;

namespace NetMonitor.App.Views;

/// <summary>Subnet device table: discovery results with names, vendors and traffic.</summary>
public sealed partial class DevicesPage : Page
{
    private readonly DevicesViewModel _viewModel;

    public DevicesPage()
    {
        InitializeComponent();

        // Cache the page so a completed scan survives switching between tabs;
        // without this every visit would trigger a fresh multi-second sweep.
        NavigationCacheMode = NavigationCacheMode.Required;

        _viewModel = new DevicesViewModel(DispatcherQueue);
        DataContext = _viewModel;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _viewModel.EnsureScanned();
    }
}
