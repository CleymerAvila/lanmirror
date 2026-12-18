using System.Globalization;
using Microsoft.UI.Xaml;
using NetMonitor.Core.Demo;
using NetMonitor.Core.Localization;
using NetMonitor.Core.Storage;

namespace NetMonitor.App;

/// <summary>Application entry point. Owns the single main window.</summary>
public sealed partial class App : Application
{
    private static readonly string LogPath = Path.Combine(
        Path.GetTempPath(), "netmonitor_crash.log");

    public App()
    {
        // Must run before InitializeComponent: the window's XAML resolves its
        // x:Uid strings against the language fixed here.
        ApplyLanguage();

        InitializeComponent();

        // The vendor lookup is offline now (embedded IEEE OUI database), so the
        // JSON cache the old API-based version wrote is dead weight. Drop it in
        // the background: best-effort, never blocks startup.
        _ = Task.Run(() =>
        {
            try
            {
                var stale = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "NetMonitor",
                    "vendor_cache.json");
                if (File.Exists(stale))
                {
                    File.Delete(stale);
                }
            }
            catch
            {
                // Read-only profile or locked file: harmless to leave behind.
            }
        });

        // WinUI swallows unhandled exceptions and terminates with 0xc000027b, which
        // gives no diagnostic. Capture the real message before that happens.
        UnhandledException += (_, e) =>
        {
            WriteLog($"UnhandledException: {e.Message}\n{e.Exception}");
            e.Handled = true;
        };
    }

    /// <summary>The active window, used by services that must dispatch to the UI thread.</summary>
    public static Window? MainWindow { get; private set; }

    /// <summary>
    /// Fixes the UI language from settings before any XAML loads: "en"/"es"
    /// override Windows, "System" follows it. Also tells <see cref="CoreText"/>
    /// whether to translate the English strings that originate in Core.
    /// </summary>
    private static void ApplyLanguage()
    {
        try
        {
            var language = Settings.Language; // loads settings.json once, reused later
            if (language is "en" or "es")
            {
                Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = language;
                CoreText.Init(language == "es");
                return;
            }

            // "System": MRT Core resolves en-US/es against the OS preferred
            // languages (Windows.Globalization.ApplicationLanguages.Languages),
            // not CultureInfo.CurrentUICulture. Use the same source so Core
            // strings switch language exactly when the XAML resources do.
            CoreText.Init(SystemPrefersSpanish());
        }
        catch (Exception ex)
        {
            WriteLog($"ApplyLanguage failed: {ex.Message}");
            CoreText.Init(false);
        }
    }

    /// <summary>
    /// True when the first supported Windows UI language is Spanish, matching
    /// how MRT Core picks between the neutral <c>es</c> and <c>en-US</c>
    /// resources. Unsupported languages are skipped; if none is supported the
    /// default (English) resources win.
    /// </summary>
    private static bool SystemPrefersSpanish()
    {
        try
        {
            foreach (var tag in Windows.Globalization.ApplicationLanguages.Languages)
            {
                if (tag.StartsWith("es", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (tag.Equals("en", StringComparison.OrdinalIgnoreCase)
                    || tag.StartsWith("en-", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return false;
        }
        catch (Exception ex)
        {
            WriteLog($"Language list unavailable: {ex.Message}");
            return CultureInfo.InstalledUICulture.TwoLetterISOLanguageName == "es";
        }
    }

    private static NetMonitorStore? _store;
    private static AppSettings? _settings;

    /// <summary>Shared SQLite history store (%LOCALAPPDATA%\NetMonitor\netmonitor.db).</summary>
    public static NetMonitorStore Store => _store ??= CreateStore();

    /// <summary>Shared user settings, loaded once at first use.</summary>
    public static AppSettings Settings => _settings ??= AppSettings.Load();

    private static NetMonitorStore CreateStore()
    {
        try
        {
            if (DemoMode.Enabled)
            {
                // Demo mode (Store screenshots): an empty in-memory database with
                // fictional history - the user's real netmonitor.db is never touched.
                var demo = new NetMonitorStore(":memory:");
                DemoData.Seed(demo);
                return demo;
            }

            var store = new NetMonitorStore();
            store.PruneOlderThan(TimeSpan.FromDays(Math.Max(1, Settings.RetentionDays)));
            return store;
        }
        catch (Exception ex)
        {
            WriteLog($"Store fallback to in-memory: {ex.Message}");
            return new NetMonitorStore(":memory:");
        }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            var window = new MainWindow();
            MainWindow = window;
            window.Activate();
            window.FitToScreen();
        }
        catch (Exception ex)
        {
            WriteLog($"OnLaunched: {ex}");
            throw;
        }
    }

    private static void WriteLog(string message)
    {
        try
        {
            File.AppendAllText(LogPath, $"[{DateTime.Now:O}] {message}\n\n");
        }
        catch
        {
            // Never let diagnostics crash the app.
        }
    }

    /// <summary>Public so window code can report setup problems to the same log.</summary>
    public static void WriteCrashLog(string message) => WriteLog(message);
}
