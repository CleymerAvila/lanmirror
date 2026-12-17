using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using NetMonitor.App.Localization;
using NetMonitor.App.ViewModels;

namespace NetMonitor.App.Views;

/// <summary>Preferences, capture status and data locations.</summary>
public sealed partial class SettingsPage : Page
{
    private readonly SettingsViewModel _viewModel;

    public SettingsPage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Required;
        _viewModel = new SettingsViewModel();
        DataContext = _viewModel;
        _viewModel.LanguageRestartRequested += ShowRestartDialogAsync;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _viewModel.CheckNpcap();
    }

    /// <summary>
    /// Resources load once per process, so a language change takes effect on
    /// the next start: offer a one-click restart instead of a silent no-op.
    /// </summary>
    private async void ShowRestartDialogAsync()
    {
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = L.Get("SetRestartTitle"),
                Content = L.Get("SetRestartMessage"),
                PrimaryButtonText = L.Get("SetRestartNow"),
                SecondaryButtonText = L.Get("SetRestartLater"),
                DefaultButton = ContentDialogButton.Primary,
            };

            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                return;
            }

            // Launch the same executable first, then leave: the new process
            // reads the language from settings.json on startup.
            if (Environment.ProcessPath is { } exe)
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = exe,
                    UseShellExecute = true,
                });
            }

            if (App.MainWindow is { } window)
            {
                window.Close();
            }
            else
            {
                Environment.Exit(0);
            }
        }
        catch (Exception ex)
        {
            App.WriteCrashLog($"Restart dialog failed: {ex.Message}");
        }
    }
}
