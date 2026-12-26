using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NetMonitor.App.Views;
using Windows.UI;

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

        // Take the caption over: Windows draws it in its own theme, so a dark
        // app on a light desktop used to sit under a white bar. TitleBar (row 0
        // of the XAML) carries the app's theme colour and is the drag region.
        try
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(TitleBar);
            Root.ActualThemeChanged += (_, _) => ApplyTitleBarTheme();
        }
        catch (Exception ex)
        {
            App.WriteCrashLog($"SetTitleBar failed: {ex.Message}");
        }

        ApplyTheme(App.Settings.Theme);
        Navigate("dashboard");
    }

    /// <summary>
    /// Applies the saved theme ("System", "Light" or "Dark") to the window root.
    /// Everything below <see cref="Root"/> inherits it, so ThemeResource lookups
    /// (the App.xaml palette) repaint immediately - including the title bar,
    /// which sits beside the NavigationView and would otherwise stay on the
    /// system theme.
    /// </summary>
    public void ApplyTheme(string theme)
    {
        Root.RequestedTheme = theme switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };

        ApplyTitleBarTheme();
    }

    // Caption palette. The buttons themselves are drawn by the system, so these
    // are the only part of the title bar the app does not paint directly.
    private static readonly Color DarkPane = Color.FromArgb(255, 0x1A, 0x1A, 0x1A);
    private static readonly Color LightPane = Color.FromArgb(255, 0xF6, 0xF5, 0xFA);
    private static readonly Color DarkInk = Color.FromArgb(255, 0xF6, 0xF1, 0xFF);
    private static readonly Color LightInk = Color.FromArgb(255, 0x1A, 0x1A, 0x1A);
    private static readonly Color DarkInkDim = Color.FromArgb(255, 0x7A, 0x70, 0x93);
    private static readonly Color LightInkDim = Color.FromArgb(255, 0x9A, 0x93, 0xAD);
    private static readonly Color DarkHover = Color.FromArgb(255, 0x2A, 0x21, 0x40);
    private static readonly Color LightHover = Color.FromArgb(255, 0xE4, 0xD9, 0xFF);
    private static readonly Color DarkPressed = Color.FromArgb(255, 0x3A, 0x30, 0x55);
    private static readonly Color LightPressed = Color.FromArgb(255, 0xD7, 0xBD, 0xFF);
    private static readonly Color Clear = Color.FromArgb(0, 0, 0, 0);

    /// <summary>True when Windows is running in a high-contrast scheme.</summary>
    private static bool IsHighContrast()
    {
        try
        {
            return new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Matches the system caption buttons to the app's effective theme. Runs on
    /// construction and on every theme change, because leaving the defaults
    /// means light buttons over a dark title bar.
    /// </summary>
    private void ApplyTitleBarTheme()
    {
        try
        {
            var titleBar = AppWindow.TitleBar;
            var theme = Root.ActualTheme;
            var dark = theme == ElementTheme.Dark;

            titleBar.BackgroundColor = dark ? DarkPane : LightPane;
            titleBar.ButtonBackgroundColor = Clear;
            titleBar.ButtonInactiveBackgroundColor = Clear;

            // High contrast is left to the system: our palette would fight the
            // scheme the user chose in Windows.
            if (IsHighContrast())
            {
                return;
            }

            titleBar.ButtonForegroundColor = dark ? DarkInk : LightInk;
            titleBar.ButtonInactiveForegroundColor = dark ? DarkInkDim : LightInkDim;
            titleBar.ButtonHoverBackgroundColor = dark ? DarkHover : LightHover;
            titleBar.ButtonPressedBackgroundColor = dark ? DarkPressed : LightPressed;
        }
        catch (Exception ex)
        {
            App.WriteCrashLog($"ApplyTitleBarTheme failed: {ex.Message}");
        }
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
