using System.Text.Json;

namespace NetMonitor.Core.Storage;

/// <summary>User preferences, persisted as JSON next to the database.</summary>
public sealed class AppSettings
{
    /// <summary>Run a device scan automatically the first time the Devices page opens.</summary>
    public bool AutoScanOnOpen { get; set; } = true;

    /// <summary>Start observed-traffic sniffing automatically after a scan (needs Npcap).</summary>
    public bool SniffByDefault { get; set; }

    /// <summary>Days of traffic/event/activity history to keep before pruning.</summary>
    public int RetentionDays { get; set; } = 30;

    /// <summary>Payload size for the speed test's download phase, in megabytes.</summary>
    public int SpeedTestDownloadMb { get; set; } = 25;

    /// <summary>UI theme: "System" (follow Windows), "Light" or "Dark".</summary>
    public string Theme { get; set; } = "System";

    /// <summary>
    /// UI language: "System" (follow Windows), "en" or "es". Applied before any
    /// resource loads; changing it later requires an app restart.
    /// </summary>
    public string Language { get; set; } = "System";

    /// <summary>Measured speed tests allowed per calendar day; anything below 1 counts as 1.</summary>
    public int SpeedTestDailyLimit { get; set; } = SpeedQuota.DefaultDailyLimit;

    /// <summary>Local day ("yyyy-MM-dd") the speed-test counter belongs to.</summary>
    public string SpeedQuotaDate { get; set; } = string.Empty;

    /// <summary>Measured speed tests recorded on <see cref="SpeedQuotaDate"/>.</summary>
    public int SpeedQuotaUsed { get; set; }

    /// <summary>Unix seconds of the last speed test, which arms the cooldown.</summary>
    public long SpeedLastRunEpoch { get; set; }

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NetMonitor", "settings.json");

    /// <summary>Loads settings; missing/corrupt file yields defaults (never throws).</summary>
    public static AppSettings Load(string? path = null)
    {
        var target = path ?? DefaultPath;
        try
        {
            if (!File.Exists(target))
            {
                return new AppSettings();
            }

            var json = File.ReadAllText(target);
            return JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
        }
        catch (JsonException)
        {
            return new AppSettings();
        }
        catch (IOException)
        {
            return new AppSettings();
        }
        catch (UnauthorizedAccessException)
        {
            return new AppSettings();
        }
    }

    public void Save(string? path = null)
    {
        var target = path ?? DefaultPath;
        var directory = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(target, json);
    }
}
