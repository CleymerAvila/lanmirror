using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NetMonitor.App.Views;

namespace NetMonitor.App;

/// <summary>Shell window: a NavigationView that swaps pages in a Frame.</summary>
public sealed partial class MainWindow : Window
{
    private bool _navigating;

    public MainWindow()
    {
        InitializeComponent();

        // Material: Mica is Windows 11-only (build 22000); Windows 10 gets
        // desktop acrylic instead, and a failing DWM must never stop the app -
        // the opaque pane/card brushes keep the UI correct with no backdrop at
        // all (they are what fixed the unreadable light-theme pane).
        try
        {
            SystemBackdrop = Environment.OSVersion.Version.Build >= 22000
                ? new MicaBackdrop()
                : new DesktopAcrylicBackdrop();
        }
        catch (Exception ex)
        {
            App.WriteCrashLog($"SystemBackdrop unavailable: {ex.Message}");
            SystemBackdrop = null;
        }

        // Same art as the exe icon for the title bar and taskbar button.
        // (ApplicationIcon covers Explorer; this covers the live window.)
        try
        {
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
            if (File.Exists(iconPath))
            {
                AppWindow.SetIcon(iconPath);
            }
        }
        catch (Exception ex)
        {
            App.WriteCrashLog($"AppWindow.SetIcon failed: {ex.Message}");
        }

        ApplyTheme(App.Settings.Theme);
        Navigate("dashboard");
    }

    /// <summary>
    /// Applies the saved theme ("System", "Light" or "Dark") to the window root.
    /// Everything below <see cref="Nav"/> inherits it, so ThemeResource lookups
    /// (the App.xaml palette) repaint immediately.
    /// </summary>
    public void ApplyTheme(string theme)
    {
        Nav.RequestedTheme = theme switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
    }

    /// <summary>
    /// Sizes the window to the display's work area. Must run after Activate(): the window
    /// opens maximized, and resizing before activation is silently ignored.
    /// </summary>
    public void FitToScreen()
    {
        try
        {
            if (AppWindow.Presenter is OverlappedPresenter presenter
                && presenter.State != OverlappedPresenterState.Restored)
            {
                presenter.Restore();
            }

            var workArea = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary)
                .WorkArea;

            var width = Math.Clamp(workArea.Width - 80, 960, 1440);
            var height = Math.Clamp(workArea.Height - 60, 640, 940);

            AppWindow.Resize(new Windows.Graphics.SizeInt32(width, height));
            AppWindow.Move(new Windows.Graphics.PointInt32(
                workArea.X + Math.Max(0, (workArea.Width - width) / 2),
                workArea.Y + Math.Max(0, (workArea.Height - height) / 2)));

            App.WriteCrashLog(
                $"FitToScreen: workArea={workArea.X},{workArea.Y} {workArea.Width}x{workArea.Height}"
                + $" -> {width}x{height}");
        }
        catch (Exception ex)
        {
            App.WriteCrashLog($"FitToScreen failed: {ex}");
        }
    }

    private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        // Fires for both user clicks and programmatic selection; only act once per change.
        if (_navigating)
        {
            return;
        }

        if (args.SelectedItem is NavigationViewItem item && item.Tag is string tag)
        {
            Navigate(tag);
        }
    }

    private void Navigate(string tag)
    {
        if (ContentFrame is null)
        {
            return;
        }

        var current = ContentFrame.CurrentSourcePageType;
        var target = tag switch
        {
            "dashboard" => typeof(DashboardPage),
            "devices" => typeof(DevicesPage),
            "history" => typeof(HistoryPage),
            "speed" => typeof(SpeedPage),
            "settings" => typeof(SettingsPage),
            _ => typeof(DashboardPage),
        };

        if (current == target)
        {
            return;
        }

        _navigating = true;
        try
        {
            ContentFrame.Navigate(target);
        }
        finally
        {
            _navigating = false;
        }
    }
}
