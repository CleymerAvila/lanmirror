using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using NetMonitor.App.Localization;
using NetMonitor.Core.Discovery;
using NetMonitor.Core.Localization;
using NetMonitor.Core.Net;
using NetMonitor.Core.Sniffing;

namespace NetMonitor.App.ViewModels;

/// <summary>
/// Backs the Devices page: runs a full discovery pass (ping sweep, name resolution,
/// services, OUI vendors) and publishes the result as an observable collection.
///
/// The sweep runs on a worker thread and every UI mutation is marshalled back
/// through the dispatcher, because <see cref="DiscoveryService"/> deliberately uses
/// ConfigureAwait(false) so a slow network can never block the UI thread.
/// </summary>
public sealed partial class DevicesViewModel : ObservableObject
{
    private readonly DispatcherQueue _dispatcher;
    private readonly DiscoveryService _discovery = new();
    private readonly PacketSniffer _sniffer = new();
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _sniffCts;
    private bool _scanStarted;
    private string _lastCidr = string.Empty;
    private string _lastGateway = string.Empty;
    private string _lastPrimaryIp = string.Empty;
    private HashSet<string> _lastLocalIps = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, (long Packets, long Bytes)> _sniffBaseline = new(StringComparer.OrdinalIgnoreCase);

    public DevicesViewModel(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
    }

    public ObservableCollection<Device> Devices { get; } = new();

    [ObservableProperty] public partial string StatusText { get; set; } = L.Get("DevNotScanned");
    [ObservableProperty] public partial bool IsScanning { get; set; }
    [ObservableProperty] public partial string SubnetLabel { get; set; } = string.Empty;
    [ObservableProperty] public partial string DeviceCountLabel { get; set; } = L.Format("DevCountFmt", 0);
    [ObservableProperty] public partial bool HasDevices { get; set; }

    [ObservableProperty] public partial bool IsSniffing { get; set; }

    [ObservableProperty] public partial string SniffStatusText { get; set; }
        = L.Get("DevSniffOff");

    /// <summary>Runs the first scan automatically; later scans come from the Rescan button.</summary>
    public void EnsureScanned()
    {
        if (_scanStarted || IsScanning)
        {
            return;
        }

        if (!App.Settings.AutoScanOnOpen)
        {
            StatusText = L.Get("DevAutoScanOff");
            return;
        }

        _scanStarted = true;
        _ = ScanAsync();
    }

    /// <summary>Starts/stops passive observed-traffic counting when the toggle flips.</summary>
    partial void OnIsSniffingChanged(bool value)
    {
        if (value)
        {
            StartSniffing();
        }
        else
        {
            StopSniffing();
        }
    }

    private void StartSniffing()
    {
        var primary = AdapterInspector.GetPrimary();
        if (primary is null || string.IsNullOrEmpty(primary.Ipv4))
        {
            SniffStatusText = L.Get("DevNoAdapter");
            IsSniffing = false;
            return;
        }

        var started = _sniffer.Start(primary.Ipv4, _lastLocalIps.Count > 0 ? _lastLocalIps : LocalIpsNow(), string.IsNullOrEmpty(_lastCidr) ? primary.Cidr : _lastCidr);
        if (!started)
        {
            SniffStatusText = CoreText.T(_sniffer.Error ?? L.Get("DevCaptureNo"));
            IsSniffing = false;
            return;
        }

        _sniffer.Reset();
        _sniffBaseline.Clear();
        SniffStatusText = L.Get("DevSniffOn");
        _sniffCts?.Cancel();
        _sniffCts?.Dispose();
        _sniffCts = new CancellationTokenSource();
        _ = SniffLoopAsync(_sniffCts.Token);
    }

    private void StopSniffing()
    {
        _sniffCts?.Cancel();
        _sniffCts?.Dispose();
        _sniffCts = null;
        _sniffer.Stop();
        SniffStatusText = L.Get("DevSniffOff");
    }

    private static HashSet<string> LocalIpsNow()
        => AdapterInspector.GetAll()
            .Select(a => a.Ipv4)
            .Where(ip => !string.IsNullOrEmpty(ip))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Applies passively learned names to every still-unnamed row. UI thread only.</summary>
    private void ApplyLearnedNames(IReadOnlyDictionary<string, string> names)
    {
        foreach (var device in Devices)
        {
            ApplyLearnedName(device, names);
        }
    }

    private void ApplyLearnedName(Device device, IReadOnlyDictionary<string, string> names)
    {
        if (device.Hostname.Length == 0
            && names.TryGetValue(device.Ip, out var learned)
            && learned.Length > 0)
        {
            device.Hostname = learned;
            device.NameSource = "sniff";
            if (device.Kind.Length == 0)
            {
                device.Kind = DeviceEnricher.GuessKind(
                    device.Ip, device.Hostname, device.Services, device.Vendor, _lastGateway);
            }

            try { App.Store.UpsertDevice(device); } catch { /* best effort */ }
        }
    }

    /// <summary>
    /// Polls the sniffer once a second and folds deltas into the device rows.
    /// Deltas are computed on a worker thread but applied via the dispatcher,
    /// because Device raises PropertyChanged for XAML bindings.
    /// </summary>
    private async Task SniffLoopAsync(CancellationToken ct)
    {
        var pending = new Dictionary<string, (long Packets, long Bytes)>(StringComparer.OrdinalIgnoreCase);
        var lastFlush = DateTime.UtcNow;

        void FlushPending()
        {
            foreach (var (ip, value) in pending)
            {
                try { App.Store.AddActivity(ip, value.Packets, value.Bytes); } catch { /* best effort */ }
            }

            pending.Clear();
            lastFlush = DateTime.UtcNow;
        }
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(1000, ct).ConfigureAwait(false);

                var snapshot = _sniffer.Snapshot();
                var deltas = new List<(string Ip, long Packets, long Bytes)>();
                foreach (var (ip, value) in snapshot)
                {
                    (long Packets, long Bytes) baseline = _sniffBaseline.TryGetValue(ip, out var prev) ? prev : (0L, 0L);
                    var dp = value.Packets - baseline.Packets;
                    var db = value.Bytes - baseline.Bytes;
                    if (dp > 0 || db > 0)
                    {
                        deltas.Add((ip, dp, db));
                    }
                }

                _sniffBaseline = new Dictionary<string, (long, long)>(snapshot, StringComparer.OrdinalIgnoreCase);

                if (deltas.Count == 0)
                {
                    // No byte deltas, but announcements may still have taught
                    // us a name (multicast mDNS/LLMNR traffic is not counted).
                    var namesOnly = _sniffer.SnapshotNames();
                    if (namesOnly.Count > 0)
                    {
                        _dispatcher.TryEnqueue(() => ApplyLearnedNames(namesOnly));
                    }

                    continue;
                }

                var learnedNames = _sniffer.SnapshotNames();
                _dispatcher.TryEnqueue(() =>
                {
                    foreach (var device in Devices)
                    {
                        var delta = deltas.FirstOrDefault(d => string.Equals(d.Ip, device.Ip, StringComparison.OrdinalIgnoreCase));
                        if (delta.Ip is not null)
                        {
                            device.ObservedPackets += (int)Math.Min(int.MaxValue, delta.Packets);
                            device.ObservedBytes += delta.Bytes;
                        }

                        // Names learned passively from sniffed mDNS/LLMNR/NetBIOS
                        // traffic fill rows the active probes could not name.
                        ApplyLearnedName(device, learnedNames);
                    }
                });

                foreach (var (ip, packets, bytes) in deltas)
                {
                    (long Packets, long Bytes) current = pending.TryGetValue(ip, out var acc) ? acc : (0L, 0L);
                    pending[ip] = (current.Packets + packets, current.Bytes + bytes);
                }

                // Persist activity at most every 5 s, and whatever remains on stop.
                if (DateTime.UtcNow - lastFlush >= TimeSpan.FromSeconds(5))
                {
                    FlushPending();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Toggle off or rescan replaced the token.
        }
        finally
        {
            FlushPending();
        }
    }

    [RelayCommand]
    public async Task ScanAsync()
    {
        if (IsScanning)
        {
            return;
        }

        var primary = AdapterInspector.GetPrimary();
        if (primary is null || string.IsNullOrEmpty(primary.Ipv4))
        {
            StatusText = L.Get("DevNoAdapterConnect");
            return;
        }

        var cidr = string.IsNullOrEmpty(primary.Cidr) ? $"{primary.Ipv4}/32" : primary.Cidr;
        _lastCidr = cidr;
        _lastGateway = primary.Gateway;
        _lastPrimaryIp = primary.Ipv4;
        SubnetLabel = L.Format("DevSubnetFmt", cidr);

        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        IsScanning = true;
        StatusText = L.Format("DevScanningFmt", cidr);

        try
        {
            var localIps = AdapterInspector.GetAll()
                .Select(a => a.Ipv4)
                .Where(ip => !string.IsNullOrEmpty(ip))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            _lastLocalIps = localIps;

            // Progress<T> captures the UI context this method was called on, so
            // status updates arrive on the UI thread without extra plumbing.
            // Core reports its progress in English; translate at this boundary.
            var progress = new Progress<string>(status => StatusText = CoreText.T(status));

            var found = await Task.Run(
                () => _discovery.DiscoverAsync(cidr, localIps, primary.Gateway, progress, ct),
                ct);

            // This machine is a device too: label it honestly instead of hiding it.
            foreach (var device in found)
            {
                if (localIps.Contains(device.Ip))
                {
                    device.Kind = "This PC";
                    device.Source = "self";
                }
            }

            MergeKnownNames(found);
            RecordScanHistory(found);

            var ordered = found
                .OrderBy(d => ParseIp(d.Ip))
                .ThenBy(d => d.Ip, StringComparer.OrdinalIgnoreCase)
                .ToList();

            // TryEnqueue posts to the UI thread; the collection must never be touched
            // from the worker thread the discovery pass ran on.
            _dispatcher.TryEnqueue(() =>
            {
                Devices.Clear();
                foreach (var device in ordered)
                {
                    Devices.Add(device);
                }

                DeviceCountLabel = L.Format("DevCountFmt", Devices.Count);
                HasDevices = Devices.Count > 0;
            });

            StatusText = found.Count > 0
                ? L.Format("DevFoundFmt", found.Count, cidr)
                : L.Format("DevNoAnswerFmt", cidr);

            // Vendors come from the embedded IEEE database (first load inflates
            // ~40k entries) and must not hold up the scan result.
            // FillVendorsAsync mutates Device.Vendor/Kind, which raise
            // PropertyChanged; running it as a UI-context continuation keeps those
            // notifications on the UI thread so bindings update safely.
            _ = FillVendorsInBackgroundAsync(ordered, primary.Gateway, ct);

            if (App.Settings.SniffByDefault && !IsSniffing)
            {
                IsSniffing = true; // setter hook starts the sniffer
            }
        }
        catch (OperationCanceledException)
        {
            StatusText = L.Get("DevCancelled");
        }
        catch (Exception ex)
        {
            StatusText = L.Format("DevFailedFmt", ex.Message);
        }
        finally
        {
            IsScanning = false;
        }
    }

    /// <summary>
    /// Fills still-unnamed/unvendored rows from the last-known history values.
    /// Naming probes over Wi-Fi multicast are probabilistic (measured live:
    /// identical passes alternately hit and miss per device), so without this
    /// a rescan would randomly blank names that were known a minute ago.
    /// </summary>
    private void MergeKnownNames(List<Device> found)
    {
        try
        {
            var known = App.Store.GetDevices()
                .ToDictionary(d => d.Ip, StringComparer.OrdinalIgnoreCase);

            foreach (var device in found)
            {
                if (!known.TryGetValue(device.Ip, out var record))
                {
                    continue;
                }

                if (device.Hostname.Length == 0 && record.Hostname.Length > 0)
                {
                    device.Hostname = record.Hostname;
                    device.NameSource = record.NameSource.Length > 0 ? record.NameSource : device.NameSource;
                }

                if (device.Vendor.Length == 0 && record.Vendor.Length > 0)
                {
                    device.Vendor = record.Vendor;
                }

                if (device.Kind.Length == 0)
                {
                    // Re-guess with merged evidence (hostname and/or vendor),
                    // otherwise a vendor-only device would stay "Unknown" here
                    // even though the background vendor fill used to type it.
                    device.Kind = DeviceEnricher.GuessKind(
                        device.Ip, device.Hostname, device.Services, device.Vendor, _lastGateway);
                }
            }
        }
        catch
        {
            // History fallback is best-effort.
        }
    }

    /// <summary>Persists the scan: inventory upserts plus online/offline events.</summary>
    private void RecordScanHistory(List<Device> found)
    {
        try
        {
            var store = App.Store;
            var knownBefore = store.KnownIps();
            var foundIps = found.Select(d => d.Ip).ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var device in found)
            {
                store.UpsertDevice(device);
                if (!knownBefore.Contains(device.Ip))
                {
                    store.AddEvent(device.Ip, "online", device.Hostname.Length > 0 ? device.Hostname : device.Source);
                }
            }

            foreach (var ip in knownBefore)
            {
                if (!foundIps.Contains(ip) && (string.Equals(ip, _lastGateway, StringComparison.OrdinalIgnoreCase)
                    || _lastLocalIps.Contains(ip) == false))
                {
                    // Only announce departures for addresses on this subnet, to
                    // avoid marking addresses from another network as offline.
                    if (NetMonitor.Core.Discovery.SubnetHelper.IsHostIn(_lastCidr, ip))
                    {
                        store.AddEvent(ip, "offline", "unseen after scan");
                    }
                }
            }
        }
        catch
        {
            // History is best-effort; a locked database must never fail a scan.
        }
    }

    private async Task FillVendorsInBackgroundAsync(
        List<Device> devices, string gatewayIp, CancellationToken ct)
    {
        try
        {
            await _discovery.FillVendorsAsync(devices, gatewayIp, ct);

            // Persist any vendors that arrived after the scan was recorded.
            foreach (var device in devices)
            {
                try { App.Store.UpsertDevice(device); } catch { /* best effort */ }
            }
        }
        catch (OperationCanceledException)
        {
            // A newer scan superseded this one.
        }
        catch
        {
            // Unreadable database: devices simply keep an empty vendor.
        }
    }

    /// <summary>Numeric ordering so 192.168.1.9 sorts before 192.168.1.10.</summary>
    private static long ParseIp(string ip)
    {
        var parts = ip.Split('.');
        if (parts.Length != 4)
        {
            return long.MaxValue;
        }

        long value = 0;
        foreach (var part in parts)
        {
            value = (value << 8) | (long.TryParse(part, out var n) ? (uint)n : 0);
        }

        return value;
    }
}
