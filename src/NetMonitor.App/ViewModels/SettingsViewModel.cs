using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetMonitor.App.Localization;
using NetMonitor.Core.Demo;
using NetMonitor.Core.Localization;
using NetMonitor.Core.Net;
using NetMonitor.Core.Sniffing;
using Windows.Storage;
using Windows.System;

namespace NetMonitor.App.ViewModels;

/// <summary>
/// Backs the Settings page. Every change is written straight back to
/// settings.json through the shared <see cref="App.Settings"/> instance, so
/// other pages observe new values immediately.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private static readonly int[] RetentionOptions = [7, 30, 90, 365];
    private static readonly int[] SizeOptions = [10, 25, 50, 100];
    private static readonly int[] LimitOptions = [5, 10, 20, 50];

    public SettingsViewModel()
    {
        var settings = App.Settings;
        AutoScanOnOpen = settings.AutoScanOnOpen;
        SniffByDefault = settings.SniffByDefault;
        RetentionIndex = IndexOf(RetentionOptions, settings.RetentionDays, fallback: 1);
        SpeedSizeIndex = IndexOf(SizeOptions, settings.SpeedTestDownloadMb, fallback: 1);
        SpeedLimitIndex = IndexOf(LimitOptions, settings.SpeedTestDailyLimit, fallback: 1);
        ThemeIndex = settings.Theme switch
        {
            "Light" => 1,
            "Dark" => 2,
            _ => 0,
        };
        LanguageIndex = settings.Language switch
        {
            "en" => 1,
            "es" => 2,
            _ => 0,
        };
        DatabasePath = DemoMode.Enabled ? L.Get("DbDemoPath") : App.Store.Path;
        IsAdmin = NetMonitor.Core.Discovery.SubnetHelper.IsAdmin();
    }

    /// <summary>
    /// Raised after the user picks a language. Resources are loaded once, so
    /// the page reacts by offering a restart (which applies the change).
    /// </summary>
    public event Action? LanguageRestartRequested;

    private static int IndexOf(int[] options, int value, int fallback)
    {
        var index = Array.IndexOf(options, value);
        return index >= 0 ? index : fallback;
    }

    [ObservableProperty] public partial bool AutoScanOnOpen { get; set; }

    [ObservableProperty] public partial bool SniffByDefault { get; set; }

    [ObservableProperty] public partial int RetentionIndex { get; set; }

    [ObservableProperty] public partial int SpeedSizeIndex { get; set; }

    [ObservableProperty] public partial int SpeedLimitIndex { get; set; }

    [ObservableProperty] public partial int ThemeIndex { get; set; }

    [ObservableProperty] public partial int LanguageIndex { get; set; }

    [ObservableProperty] public partial string StatusText { get; set; } = string.Empty;

    [ObservableProperty] public partial string NpcapStatusText { get; set; }
        = L.Get("SetNpcapIdle");

    public string DatabasePath { get; }

    /// <summary>Localized "Database: {path}" line (Bindings have no StringFormat).</summary>
    public string DatabaseLine => L.Get("SetDatabaseLabel") + DatabasePath;

    /// <summary>Localized "Settings: {path}" line.</summary>
    public string SettingsLine => L.Get("SetSettingsLabel") + NetMonitor.Core.Storage.AppSettings.DefaultPath;

    public bool IsAdmin { get; }

    public string AdminLabel => IsAdmin
        ? L.Get("SetAdminElevated")
        : L.Get("SetAdminStandard");

    partial void OnAutoScanOnOpenChanged(bool value) => Save(s => s.AutoScanOnOpen = value);
    partial void OnSniffByDefaultChanged(bool value) => Save(s => s.SniffByDefault = value);
    partial void OnRetentionIndexChanged(int value)
        => Save(s => s.RetentionDays = RetentionOptions[Math.Clamp(value, 0, RetentionOptions.Length - 1)]);
    partial void OnSpeedSizeIndexChanged(int value)
        => Save(s => s.SpeedTestDownloadMb = SizeOptions[Math.Clamp(value, 0, SizeOptions.Length - 1)]);
    partial void OnSpeedLimitIndexChanged(int value)
        => Save(s => s.SpeedTestDailyLimit = LimitOptions[Math.Clamp(value, 0, LimitOptions.Length - 1)]);

    partial void OnThemeIndexChanged(int value)
    {
        var theme = value switch
        {
            1 => "Light",
            2 => "Dark",
            _ => "System",
        };

        Save(s => s.Theme = theme);

        // Repaint the running window immediately (the theme dictionaries in
        // App.xaml resolve per element through ThemeResource).
        if (App.MainWindow is MainWindow window)
        {
            window.ApplyTheme(theme);
        }
    }

    partial void OnLanguageIndexChanged(int value)
    {
        var language = value switch
        {
            1 => "en",
            2 => "es",
            _ => "System",
        };

        // Fires once during construction from the saved value: nothing to do.
        if (language == App.Settings.Language)
        {
            return;
        }

        Save(s => s.Language = language);
        StatusText = L.Get("SetLangSaved");
        LanguageRestartRequested?.Invoke();
    }

    private void Save(Action<NetMonitor.Core.Storage.AppSettings> apply)
    {
        try
        {
            apply(App.Settings);
            App.Settings.Save();
            StatusText = L.Get("SetSaved");
        }
        catch (Exception ex)
        {
            StatusText = L.Format("SetSaveFailedFmt", ex.Message);
        }
    }

    [RelayCommand]
    public void CheckNpcap()
    {
        var primaryIp = AdapterInspector.GetPrimary()?.Ipv4;
        var ok = PacketSniffer.TryProbe(primaryIp, out var description, out var error);
        NpcapStatusText = ok
            ? L.Format("SetCaptureOkFmt", description)
            : CoreText.T(error ?? L.Get("SetCaptureNo"));
    }

    [RelayCommand]
    public async Task OpenDataFolderAsync()
    {
        try
        {
            var folder = await StorageFolder.GetFolderFromPathAsync(
                Path.GetDirectoryName(DatabasePath) ?? ".");
            await Launcher.LaunchFolderAsync(folder);
        }
        catch (Exception ex)
        {
            StatusText = L.Format("SetOpenFailedFmt", ex.Message);
        }
    }

    [RelayCommand]
    public void PruneNow()
    {
        try
        {
            App.Store.PruneOlderThan(TimeSpan.FromDays(App.Settings.RetentionDays));
            StatusText = L.Format("SetPrunedFmt", App.Settings.RetentionDays);
        }
        catch (Exception ex)
        {
            StatusText = L.Format("SetPruneFailedFmt", ex.Message);
        }
    }
}
