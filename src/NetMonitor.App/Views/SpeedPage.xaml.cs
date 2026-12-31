using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using NetMonitor.App.ViewModels;

namespace NetMonitor.App.Views;

/// <summary>One-click speed test: Cloudflare first, M-Lab ndt7 as fallback.</summary>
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
        _viewModel.RefreshQuota(); // the daily cap may have changed in Settings
    }
}
