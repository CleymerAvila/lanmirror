using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using NetMonitor.App.Localization;
using NetMonitor.Core.Connectivity;
using NetMonitor.Core.Demo;
using NetMonitor.Core.Storage;
using SpeedTestService = NetMonitor.Core.Connectivity.SpeedTestService;

namespace NetMonitor.App.ViewModels;

/// <summary>
/// Backs the Speed test page: ping + download + upload against public backends
/// (Cloudflare first, M-Lab ndt7 as fallback). A daily cap and a short cooldown
/// keep repeated runs from getting the client rate-limited, and every failure
/// surfaces its real cause instead of a bare "failed".
/// </summary>
public sealed partial class SpeedViewModel : ObservableObject
{
    private CancellationTokenSource? _cts;

    public ObservableCollection<SpeedTestRecord> Recent { get; } = new();

    [ObservableProperty] public partial bool IsRunning { get; set; }

    [ObservableProperty] public partial string StatusText { get; set; } = L.Get("SpeedIdle");

    [ObservableProperty] public partial string PhaseLabel { get; set; } = string.Empty;

    /// <summary>Why a phase failed, e.g. "download failed: HTTP 429". Empty when all is well.</summary>
    [ObservableProperty] public partial string ErrorText { get; set; } = string.Empty;

    /// <summary>"N of M left today", the remaining cooldown, or the limit notice.</summary>
    [ObservableProperty] public partial string QuotaText { get; set; } = string.Empty;

    /// <summary>Which backend actually served the last run.</summary>
    [ObservableProperty] public partial string ProviderText { get; set; } = L.Format("SpdProviderFmt", "—");

    [ObservableProperty] public partial string DownLabel { get; set; } = "—";

    [ObservableProperty] public partial string UpLabel { get; set; } = "—";

    [ObservableProperty] public partial string PingLabel { get; set; } = "—";

    [ObservableProperty] public partial string JitterLabel { get; set; } = "—";

    [ObservableProperty] public partial string LossLabel { get; set; } = "—";

    [ObservableProperty] public partial double ProgressValue { get; set; }

    public SpeedViewModel()
    {
        // Counts the cooldown down in place: without this the line would keep
        // saying "next test in 30 s" until the user happened to navigate.
        _quotaTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _quotaTimer.Interval = TimeSpan.FromSeconds(1);
        _quotaTimer.Tick += (_, _) => RefreshQuota();

        RefreshQuota();
    }

    private readonly DispatcherQueueTimer _quotaTimer;

    public void RefreshRecent()
    {
        Recent.Clear();
        try
        {
            foreach (var test in App.Store.GetSpeedTests(limit: 10)) Recent.Add(test);
        }
        catch
        {
            // History list is decorative; the live result matters more.
        }
    }

    /// <summary>Recomputes the quota line after a run or a settings change.</summary>
    public void RefreshQuota()
    {
        if (DemoMode.Enabled)
        {
            // Store captures must not carry this machine's real counters or a
            // leftover cooldown, so demo mode always shows a fixed line.
            QuotaText = L.Format("SpdQuotaFmt", 7, 10);
            _quotaTimer.Stop();
            return;
        }

        var settings = App.Settings;
        var limit = Math.Max(1, settings.SpeedTestDailyLimit);
        var now = DateTimeOffset.Now;
        var decision = SpeedQuota.Check(
            settings.SpeedQuotaDate,
            settings.SpeedQuotaUsed,
            settings.SpeedLastRunEpoch,
            limit,
            now,
            out var waitSeconds);

        QuotaText = decision switch
        {
            SpeedQuota.Decision.LimitReached => L.Get("SpdQuotaNone"),
            SpeedQuota.Decision.Cooldown => L.Format("SpdCooldownFmt", waitSeconds),
            _ => L.Format("SpdQuotaFmt", Math.Max(0, limit - UsedToday(settings, now)), limit),
        };

        // Only tick while a countdown is actually running; the line goes back to
        // "N of M left" by itself the moment the cooldown expires.
        if (decision == SpeedQuota.Decision.Cooldown)
        {
            _quotaTimer.Start();
        }
        else
        {
            _quotaTimer.Stop();
        }
    }

    [RelayCommand]
    public async Task RunAsync()
    {
        if (IsRunning) return;

        var settings = App.Settings;
        var now = DateTimeOffset.Now;

        // Demo mode (Store captures) stays deterministic: no counters, no gates.
        if (!DemoMode.Enabled)
        {
            var decision = SpeedQuota.Check(
                settings.SpeedQuotaDate,
                settings.SpeedQuotaUsed,
                settings.SpeedLastRunEpoch,
                Math.Max(1, settings.SpeedTestDailyLimit),
                now,
                out var waitSeconds);

            if (decision == SpeedQuota.Decision.LimitReached)
            {
                StatusText = L.Get("SpdQuotaNone");
                RefreshQuota();
                return;
            }

            if (decision == SpeedQuota.Decision.Cooldown)
            {
                StatusText = L.Format("SpdCooldownFmt", waitSeconds);
                RefreshQuota();
                return;
            }
        }

        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        IsRunning = true;
        ProgressValue = 0;
        StatusText = L.Get("SpeedRunning");
        PhaseLabel = L.Get("SpeedMeasuring");
        ErrorText = string.Empty;

        // Progress<T> is created on the UI thread, so callbacks land here safely.
        var progress = new Progress<SpeedProgress>(p =>
        {
            var phase = p.Phase == "download" ? L.Get("SpeedPhaseDownload") : L.Get("SpeedPhaseUpload");
            PhaseLabel = $"{phase}: {p.Mbps:0.#} Mbps ({ByteFormatter.Bytes(p.BytesDone)})";
            ProgressValue = p.Phase == "download" ? Math.Min(50, p.Mbps) : 50 + Math.Min(50, p.Mbps);
            if (p.Phase == "download") DownLabel = $"{p.Mbps:0.#} Mbps";
            else UpLabel = $"{p.Mbps:0.#} Mbps";
        });

        SpeedTestResult? result = null;
        try
        {
            result = await SpeedTestService.RunAsync(
                downloadMb: settings.SpeedTestDownloadMb,
                pingTarget: "1.1.1.1",
                progress: progress,
                ct: ct);

            PingLabel = result.PingMs > 0 ? $"{result.PingMs:0} ms" : L.Get("SpeedNoReply");
            JitterLabel = $"{result.JitterMs:0.#} ms";
            LossLabel = $"{result.LossPercent:0}%";
            DownLabel = result.DownloadOk ? $"{result.DownMbps:0.#} Mbps" : L.Get("SpeedFailLabel");
            UpLabel = result.UploadOk ? $"{result.UpMbps:0.#} Mbps" : L.Get("SpeedFailLabel");
            PhaseLabel = string.Empty;
            ProgressValue = 100;
            ErrorText = DescribeFailures(result);
            ProviderText = L.Format("SpdProviderFmt", ProviderLabel(result));

            StatusText = (result.DownloadOk, result.UploadOk) switch
            {
                (true, true) => L.Get("SpeedDone"),
                (false, false) => L.Get("SpeedAllFailed"),
                _ => L.Get("SpeedPartial"),
            };

            StoreResult(result);
            RefreshRecent();
        }
        catch (OperationCanceledException)
        {
            StatusText = L.Get("SpeedCancelled");
            PhaseLabel = string.Empty;
        }
        catch (Exception ex)
        {
            StatusText = L.Format("SpeedFailedFmt", ex.Message);
            PhaseLabel = string.Empty;
        }
        finally
        {
            IsRunning = false;
            RecordRun(result);
            RefreshQuota();
        }
    }

    [RelayCommand]
    public void Cancel()
    {
        _cts?.Cancel();
    }

    /// <summary>
    /// Saves the outcome. A run that measured nothing never lands in History -
    /// zero rows only ever made the list look broken.
    /// </summary>
    private static void StoreResult(SpeedTestResult result)
    {
        try
        {
            if (result.AnyOk)
            {
                App.Store.AddSpeedTest(new SpeedTestRecord(
                    DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                    result.DownMbps, result.UpMbps, result.PingMs, result.JitterMs, result.LossPercent));
            }

            var detail = result.AnyOk
                ? $"down {result.DownMbps:0.#} Mbps, up {result.UpMbps:0.#} Mbps, ping {result.PingMs:0} ms"
                : $"failed ({result.DownloadStatus}/{result.UploadStatus})";
            App.Store.AddEvent("", "speedtest", detail);
        }
        catch
        {
            // Saving the result is best-effort.
        }
    }

    /// <summary>
    /// Persists the run counters: every run arms the cooldown, but only a run
    /// that actually measured something consumes the daily cap, so a failing
    /// backend can never lock the user out of testing.
    /// </summary>
    private void RecordRun(SpeedTestResult? result)
    {
        if (DemoMode.Enabled)
        {
            return; // demo runs must not touch the real counters
        }

        try
        {
            var settings = App.Settings;
            var now = DateTimeOffset.Now;
            var (day, used) = SpeedQuota.Roll(settings.SpeedQuotaDate, settings.SpeedQuotaUsed, now);

            settings.SpeedQuotaDate = day;
            settings.SpeedQuotaUsed = result?.AnyOk == true ? used + 1 : used;
            settings.SpeedLastRunEpoch = now.ToUnixTimeSeconds();
            settings.Save();
        }
        catch
        {
            // Quota bookkeeping must never break the test itself.
        }
    }

    private static int UsedToday(AppSettings settings, DateTimeOffset now)
        => settings.SpeedQuotaDate == SpeedQuota.DayOf(now)
            ? Math.Max(0, settings.SpeedQuotaUsed)
            : 0;

    /// <summary>One localized reason per failed phase, joined for the status line.</summary>
    private static string DescribeFailures(SpeedTestResult result)
    {
        var parts = new List<string>();

        if (!result.DownloadOk)
        {
            parts.Add(L.Format(
                "SpeedPhaseFailedFmt",
                L.Get("SpeedPhaseDownload"),
                Reason(result.DownloadStatus, result.DownloadHttpCode)));
        }

        if (!result.UploadOk)
        {
            parts.Add(L.Format(
                "SpeedPhaseFailedFmt",
                L.Get("SpeedPhaseUpload"),
                Reason(result.UploadStatus, result.UploadHttpCode)));
        }

        return string.Join("; ", parts);
    }

    /// <summary>Core returns an English status; the wording happens here, at the display boundary.</summary>
    private static string Reason(SpeedPhaseStatus status, int code) => status switch
    {
        SpeedPhaseStatus.Timeout => L.Get("SpeedErrTimeout"),
        SpeedPhaseStatus.Blocked => L.Format("SpeedErrBlocked", code),
        SpeedPhaseStatus.RateLimited => L.Get("SpeedErrRateLimited"),
        SpeedPhaseStatus.Payload => L.Format("SpeedErrPayload", code),
        SpeedPhaseStatus.ServerError => L.Format("SpeedErrServer", code),
        SpeedPhaseStatus.Network => L.Get("SpeedErrNetwork"),
        _ => L.Get("SpeedErrUnknown"),
    };

    private static string ProviderLabel(SpeedTestResult result)
    {
        var names = new List<string>();

        AddName(names, result.DownProvider);
        AddName(names, result.UpProvider);

        return names.Count > 0 ? string.Join(" + ", names) : "—";
    }

    private static void AddName(List<string> names, SpeedProvider provider)
    {
        // Backend names are proper nouns: shown as they are, in both languages.
        var name = provider switch
        {
            SpeedProvider.Cloudflare => "speed.cloudflare.com",
            SpeedProvider.Mlab => "M-Lab ndt7",
            _ => string.Empty,
        };

        if (name.Length > 0 && !names.Contains(name))
        {
            names.Add(name);
        }
    }
}
