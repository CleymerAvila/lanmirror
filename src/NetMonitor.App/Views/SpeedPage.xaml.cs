using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using NetMonitor.App.ViewModels;

namespace NetMonitor.App.Views;

/// <summary>One-click Cloudflare speed test.</summary>
public sealed partial class SpeedPage : Page
{
    private readonly SpeedViewModel _viewModel;

    public SpeedPage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Required;
        _viewModel = new SpeedViewModel();
        DataContext = _viewModel;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _viewModel.RefreshRecent();
    }
}
