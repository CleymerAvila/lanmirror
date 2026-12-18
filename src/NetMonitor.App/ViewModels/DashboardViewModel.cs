using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using NetMonitor.App.Localization;
using NetMonitor.Core.Connectivity;
using NetMonitor.Core.Demo;
using NetMonitor.Core.Monitoring;
using NetMonitor.Core.Net;
using System.Net.NetworkInformation;
using PublicIpService = NetMonitor.Core.Connectivity.PublicIp;

namespace NetMonitor.App.ViewModels;

/// <summary>
/// Backs the Dashboard page. A background loop samples adapter counters, latency and the
/// public IP, then marshals one immutable snapshot onto the UI thread so bindings are
/// never updated from a worker thread.
/// </summary>
public sealed partial class DashboardViewModel : ObservableObject
{
    private const int RateIntervalMs = 1000;
    private const int AdapterIntervalTicks = 10;    // every 10 s
    private const int PingIntervalTicks = 6;         // every 6 s
    private const int PublicIpIntervalTicks = 60;    // every 60 s

    private readonly DispatcherQueue _dispatcher;
    private readonly RateMeter _rateMeter = new();
    private readonly CancellationTokenSource _cts = new();

    private NetworkInterface? _primaryNic;
    private Task? _loop;
    private int _tick;
    private bool _started;
    private long _recordedRx = -1;
    private long _recordedTx = -1;

    public DashboardViewModel(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
    }

    /// <summary>Raised on the UI thread after every applied snapshot; the chart redraws from this.</summary>
    public event Action? SnapshotUpdated;

    public IReadOnlyList<RateSample> RateHistory => _rateMeter.History;

    /// <summary>Processes ranked by active connections (no per-process byte counters on Windows).</summary>
    public ObservableCollection<ProcessNetworkInfo> TopProcesses { get; } = new();

    [ObservableProperty] public partial string AdapterName { get; set; } = L.Get("DashDetecting");
    [ObservableProperty] public partial string AdapterDescription { get; set; } = string.Empty;
    [ObservableProperty] public partial string IpAddress { get; set; } = "-";
    [ObservableProperty] public partial string SubnetMask { get; set; } = "-";
    [ObservableProperty] public partial string Gateway { get; set; } = "-";
    [ObservableProperty] public partial string DnsServers { get; set; } = "-";
    [ObservableProperty] public partial string MacAddress { get; set; } = "-";
    [ObservableProperty] public partial string LinkSpeed { get; set; } = "-";
    [ObservableProperty] public partial string DhcpLabel { get; set; } = "-";
    [ObservableProperty] public partial string AdapterStatus { get; set; } = L.Get("DashChecking");
    [ObservableProperty] public partial bool IsPrimaryAdapter { get; set; }
    [ObservableProperty] public partial bool IsWireless { get; set; }

    [ObservableProperty] public partial string InternetStatus { get; set; } = L.Get("DashCheckingDots");
    [ObservableProperty] public partial string PublicIp { get; set; } = "-";
    [ObservableProperty] public partial bool IsOnline { get; set; }

    [ObservableProperty] public partial string DownRate { get; set; } = "0 B/s";
    [ObservableProperty] public partial string UpRate { get; set; } = "0 B/s";
    [ObservableProperty] public partial double DownRateValue { get; set; }
    [ObservableProperty] public partial double UpRateValue { get; set; }

    [ObservableProperty] public partial string LatencySummary { get; set; } = L.Get("DashMeasuring");
    [ObservableProperty] public partial string LatencyTarget { get; set; } = string.Empty;
    [ObservableProperty] public partial double PingAvg { get; set; }
    [ObservableProperty] public partial double PingJitter { get; set; }
    [ObservableProperty] public partial double PingLoss { get; set; }
    [ObservableProperty] public partial string PingAvgLabel { get; set; } = "-";
    [ObservableProperty] public partial string PingJitterLabel { get; set; } = "-";
    [ObservableProperty] public partial string PingLossLabel { get; set; } = "-";

    [ObservableProperty] public partial string LastUpdated { get; set; } = "-";
    [ObservableProperty] public partial string StatusMessage { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial bool IsOffline { get; set; }

    public void Start()
    {
        if (_started)
        {
            return;
        }

        _started = true;
        _loop = Task.Run(RunAsync);
    }

    public async Task StopAsync()
    {
        _cts.Cancel();
        try
        {
            if (_loop is not null)
            {
                await _loop.ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on shutdown.
        }
    }

    private async Task RunAsync()
    {
        var token = _cts.Token;
        while (!token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(RateIntervalMs, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            _tick++;

            try
            {
                await SampleAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                // A single failed sample must never kill the loop.
                Enqueue(() => StatusMessage = L.Format("DashSampleFailedFmt", ex.Message));
            }
        }
    }

    private async Task SampleAsync(CancellationToken token)
    {
        // --- adapters -------------------------------------------------------
        if (_tick == 1 || _tick % AdapterIntervalTicks == 0)
        {
            RefreshAdapters();
        }

        // --- throughput -----------------------------------------------------
        double down = 0, up = 0;
        long rxTotal = 0, txTotal = 0;
        if (DemoMode.Enabled)
        {
            // Demo mode: synthetic counters feed the meter so the rates and the
            // chart look alive without reading the real adapter.
            (rxTotal, txTotal) = DemoData.NextCounters();
            (down, up) = _rateMeter.Update(rxTotal, txTotal);
        }
        else if (_primaryNic is not null)
        {
            try
            {
                var stats = _primaryNic.GetIPv4Statistics();
                rxTotal = stats.BytesReceived;
                txTotal = stats.BytesSent;
                (down, up) = _rateMeter.Update(rxTotal, txTotal);
            }
            catch (NetworkInformationException)
            {
                // Adapter went away between samples; it is re-discovered on the next adapter tick.
                _primaryNic = null;
            }
        }

        // --- history: record this interval's deltas every 10 s --------------
        // The baseline is taken on the very first sample, so the first recorded
        // interval is the first 10 s rather than the second.
        if (_primaryNic is not null && rxTotal > 0)
        {
            try
            {
                if (_recordedRx < 0)
                {
                    _recordedRx = rxTotal;
                    _recordedTx = txTotal;
                }
                else if (_tick % 10 == 0)
                {
                    App.Store.AddTraffic(
                        _primaryNic.Name,
                        sentDelta: Math.Max(0, txTotal - _recordedTx),
                        recvDelta: Math.Max(0, rxTotal - _recordedRx));
                    _recordedRx = rxTotal;
                    _recordedTx = txTotal;
                }
            }
            catch
            {
                // History is best-effort; the live dashboard must not care.
            }
        }

        // --- top processes by active connections -----------------------------
        IReadOnlyList<ProcessNetworkInfo>? processes = null;
        if (_tick == 1 || _tick % 10 == 0)
        {
            try
            {
                processes = ProcessConnections.GetTop(limit: 6);
            }
            catch
            {
                // Enumeration failed this round; keep the previous list.
            }
        }

        // --- latency --------------------------------------------------------
        PingStats? gatewayPing = null;
        if (_tick == 1 || _tick % PingIntervalTicks == 0)
        {
            var target = CurrentGatewayPingTarget();
            if (target is not null)
            {
                gatewayPing = await PingProbe.RunAsync(target, count: 3, timeoutMs: 800, token)
                    .ConfigureAwait(false);
            }
        }

        // --- public IP ------------------------------------------------------
        PublicIpInfo? publicIpInfo = null;
        if (_tick == 1 || _tick % PublicIpIntervalTicks == 0)
        {
            publicIpInfo = await PublicIpService.GetAsync(token).ConfigureAwait(false);
        }

        var snapshot = new Snapshot(
            // In demo mode _primaryNic stays null (the fictional adapter id matches
            // no real NIC), but the demo adapter must still be displayed.
            Adapter: _primaryNic is null && !DemoMode.Enabled
                ? null
                : AdapterInspector.GetPrimary(),
            DownBps: down,
            UpBps: up,
            History: _rateMeter.History,
            GatewayPing: gatewayPing,
            PublicIp: publicIpInfo,
            PublicIpChecked: _tick == 1 || _tick % PublicIpIntervalTicks == 0,
            Processes: processes,
            CapturedAt: DateTime.Now);

        Enqueue(() => Apply(snapshot));
    }

    private void RefreshAdapters()
    {
        var adapters = AdapterInspector.GetAll();
        var primary = adapters.FirstOrDefault(a => a.IsPrimary) ?? adapters.FirstOrDefault();
        _primaryNic = primary is null
            ? null
            : NetworkInterface.GetAllNetworkInterfaces()
                .FirstOrDefault(n => n.Id == primary.Id);

        var snapshot = new Snapshot(
            Adapter: primary,
            DownBps: 0,
            UpBps: 0,
            History: _rateMeter.History,
            GatewayPing: null,
            PublicIp: null,
            PublicIpChecked: false,
            Processes: null,
            CapturedAt: DateTime.Now);

        Enqueue(() => ApplyAdapter(snapshot));
    }

    private string? CurrentGatewayPingTarget()
    {
        var gateway = Gateway;
        return string.IsNullOrWhiteSpace(gateway) || gateway == "-" ? "8.8.8.8" : gateway;
    }

    private void Enqueue(Action apply)
    {
        _dispatcher.TryEnqueue(() =>
        {
            apply();
            SnapshotUpdated?.Invoke();
        });
    }

    private void ApplyAdapter(Snapshot snapshot)
    {
        if (snapshot.Adapter is null)
        {
            AdapterName = L.Get("DashNoAdapter");
            AdapterDescription = L.Get("DashNoAdapterDesc");
            IsOnline = false;
            IsOffline = true;
            InternetStatus = L.Get("DashNoAdapterShort");
            return;
        }

        var a = snapshot.Adapter;
        AdapterName = a.Name;
        AdapterDescription = a.Description;
        IpAddress = a.Cidr;
        SubnetMask = a.SubnetMask;
        Gateway = string.IsNullOrEmpty(a.Gateway) ? L.Get("DashNone") : a.Gateway;
        DnsServers = a.DnsServers.Count > 0 ? string.Join(", ", a.DnsServers) : L.Get("DashNone");
        MacAddress = string.IsNullOrEmpty(a.Mac) ? "-" : a.Mac;
        LinkSpeed = a.LinkSpeedLabel;
        DhcpLabel = a.IsDhcpEnabled ? "DHCP" : L.Get("DashStatic");
        AdapterStatus = a.IsUp ? L.Get("DashConnected") : L.Get("DashDisconnected");
        IsPrimaryAdapter = a.IsPrimary;
        IsWireless = a.IsWireless;
    }

    private void Apply(Snapshot snapshot)
    {
        ApplyAdapter(snapshot);

        DownRateValue = snapshot.DownBps;
        UpRateValue = snapshot.UpBps;
        DownRate = ByteFormatter.Rate(snapshot.DownBps);
        UpRate = ByteFormatter.Rate(snapshot.UpBps);

        if (snapshot.GatewayPing is { } ping)
        {
            LatencyTarget = ping.Host;
            LatencySummary = ping.AnyReceived
                ? L.Format(
                    "DashLatencyFmt",
                    ping.AvgMs.ToString("0.0"),
                    ping.JitterMs.ToString("0.0"),
                    ping.LossPercent.ToString("0.#"))
                : L.Get("DashNoReply");
            PingAvg = ping.AvgMs;
            PingJitter = ping.JitterMs;
            PingLoss = ping.LossPercent;

            // WinUI's Binding has no StringFormat, so the view model formats for display.
            PingAvgLabel = ping.AnyReceived ? ping.AvgMs.ToString("0") : "-";
            PingJitterLabel = ping.AnyReceived ? ping.JitterMs.ToString("0.0") : "-";
            PingLossLabel = ping.AnyReceived ? ping.LossPercent.ToString("0") : "100";
        }

        if (snapshot.PublicIpChecked)
        {
            if (snapshot.PublicIp is { } ip)
            {
                PublicIp = ip.Ip;
                IsOnline = true;
                IsOffline = false;
                InternetStatus = L.Get("DashStatusOnline");
            }
            else
            {
                // The lookup ran and returned nothing: offline, or blocked by a proxy.
                IsOnline = false;
                IsOffline = true;
                InternetStatus = L.Get("DashStatusNoPublicIp");
            }
        }

        if (snapshot.Processes is { } processes)
        {
            TopProcesses.Clear();
            foreach (var process in processes)
            {
                TopProcesses.Add(process);
            }
        }

        LastUpdated = snapshot.CapturedAt.ToString("HH:mm:ss");
        StatusMessage = string.Empty;
    }

    private sealed record Snapshot(
        AdapterInfo? Adapter,
        double DownBps,
        double UpBps,
        IReadOnlyList<RateSample> History,
        PingStats? GatewayPing,
        PublicIpInfo? PublicIp,
        bool PublicIpChecked,
        IReadOnlyList<ProcessNetworkInfo>? Processes,
        DateTime CapturedAt);
}
