using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetMonitor.App.Localization;
using NetMonitor.Core.Connectivity;
using NetMonitor.Core.Storage;
using SpeedTestService = NetMonitor.Core.Connectivity.SpeedTestService;

namespace NetMonitor.App.ViewModels;

/// <summary>Backs the Speed test page: ping + download + upload against Cloudflare.</summary>
public sealed partial class SpeedViewModel : ObservableObject
{
    private CancellationTokenSource? _cts;

    public ObservableCollection<SpeedTestRecord> Recent { get; } = new();

    [ObservableProperty] public partial bool IsRunning { get; set; }

    [ObservableProperty] public partial string StatusText { get; set; } = L.Get("SpeedIdle");

    [ObservableProperty] public partial string PhaseLabel { get; set; } = string.Empty;

    [ObservableProperty] public partial string DownLabel { get; set; } = "—";

    [ObservableProperty] public partial string UpLabel { get; set; } = "—";

    [ObservableProperty] public partial string PingLabel { get; set; } = "—";

    [ObservableProperty] public partial string JitterLabel { get; set; } = "—";

    [ObservableProperty] public partial string LossLabel { get; set; } = "—";

    [ObservableProperty] public partial double ProgressValue { get; set; }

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

    [RelayCommand]
    public async Task RunAsync()
    {
        if (IsRunning) return;

        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        IsRunning = true;
        ProgressValue = 0;
        StatusText = L.Get("SpeedRunning");
        PhaseLabel = L.Get("SpeedMeasuring");

        // Progress<T> is created on the UI thread, so callbacks land here safely.
        var progress = new Progress<SpeedProgress>(p =>
        {
            var phase = p.Phase == "download" ? L.Get("SpeedPhaseDownload") : L.Get("SpeedPhaseUpload");
            PhaseLabel = $"{phase}: {p.Mbps:0.#} Mbps ({ByteFormatter.Bytes(p.BytesDone)})";
            ProgressValue = p.Phase == "download" ? Math.Min(50, p.Mbps) : 50 + Math.Min(50, p.Mbps);
            if (p.Phase == "download") DownLabel = $"{p.Mbps:0.#} Mbps";
            else UpLabel = $"{p.Mbps:0.#} Mbps";
        });

        try
        {
            var result = await SpeedTestService.RunAsync(
                downloadMb: App.Settings.SpeedTestDownloadMb,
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
            StatusText = result.DownloadOk || result.UploadOk
                ? L.Get("SpeedDone")
                : L.Get("SpeedAllFailed");

            try
            {
                App.Store.AddSpeedTest(new SpeedTestRecord(
                    DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                    result.DownMbps, result.UpMbps, result.PingMs, result.JitterMs, result.LossPercent));
                App.Store.AddEvent("", "speedtest",
                    $"down {result.DownMbps:0.#} Mbps, up {result.UpMbps:0.#} Mbps, ping {result.PingMs:0} ms");
            }
            catch
            {
                // Saving the result is best-effort.
            }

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
        }
    }

    [RelayCommand]
    public void Cancel()
    {
        _cts?.Cancel();
    }
}
