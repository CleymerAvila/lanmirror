using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using NetMonitor.App.ViewModels;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace NetMonitor.App.Views;

/// <summary>Stored history and CSV export.</summary>
public sealed partial class HistoryPage : Page
{
    private readonly HistoryViewModel _viewModel;

    public HistoryPage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Required;
        _viewModel = new HistoryViewModel();
        DataContext = _viewModel;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _viewModel.Refresh();
    }

    private async void ExportButton_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        try
        {
            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");

            var hwnd = WindowNative.GetWindowHandle(App.MainWindow!);
            InitializeWithWindow.Initialize(picker, hwnd);

            var folder = await picker.PickSingleFolderAsync();
            if (folder is null)
            {
                return; // User cancelled.
            }

            _viewModel.ExportTo(folder.Path);
        }
        catch (Exception ex)
        {
            _viewModel.StatusText = Localization.L.Format("HisExportFailedFmt", ex.Message);
        }
    }
}
