using NetMonitor.Core.Connectivity;
using NetMonitor.Core.Discovery;
using NetMonitor.Core.Monitoring;
using NetMonitor.Core.Net;
using NetMonitor.Core.Storage;

namespace NetMonitor.Core.Demo;

/// <summary>
/// Canned, entirely fictional data behind <see cref="DemoMode"/>: a made-up
/// 192.168.1.0/24 LAN whose public addresses all come from the RFC 5737 /
/// RFC 3849 documentation ranges, so Store screenshots can never expose a
/// real network. Nothing here reads the machine's adapters, database or
/// history; the counters only ever grow so the live views look alive.
/// </summary>
public static class DemoData
{
    /// <summary>Gateway of the fictional LAN.</summary>
    public const string GatewayIp = "192.168.1.1";

    /// <summary>This machine's address on the fictional LAN.</summary>
    public const string SelfIp = "192.168.1.42";

    /// <summary>Public IP in TEST-NET-3 (RFC 5737): reserved for documentation, never real.</summary>
    public static PublicIpInfo PublicIp { get; } = new("203.0.113.42");

    // ------------------------------------------------------------- adapters ---

    private static readonly IReadOnlyList<AdapterInfo> AdapterList =
    [
        new AdapterInfo(
            Name: "Wi-Fi",
            Description: "Intel(R) Wi-Fi 6E AX211 160MHz",
            Id: "{demo-adapter-0000-0000-0000-000000000000}",
            IfIndex: 14,
            Ipv4: SelfIp,
            SubnetMask: "255.255.255.0",
            Gateway: GatewayIp,
            DnsServers: [GatewayIp, "1.1.1.1"],
            Mac: "a4:17:31:5e:2c:9b",
            LinkSpeedBps: 1_200_000_000,
            IsDhcpEnabled: true,
            IsUp: true,
            IsWireless: true,
            IsLoopback: false)
        {
            IsPrimary = true,
        },
    ];

    /// <summary>The fictional LAN's adapters, primary first.</summary>
    public static IReadOnlyList<AdapterInfo> Adapters() => AdapterList;

    // -------------------------------------------------------------- devices ---

    /// <summary>The fictional LAN, freshly built for every scan.</summary>
    public static List<Device> NewDevices()
    {
        var now = DateTime.Now;
        var devices = new List<Device>();

        void Add(
            string ip, string mac, string vendor, string hostname, string nameSource,
            string kind, string source, int seenHoursAgo, params string[] services)
        {
            var device = new Device
            {
                Ip = ip,
                Mac = mac,
                Vendor = vendor,
                Hostname = hostname,
                NameSource = nameSource,
                Kind = kind,
                Source = source,
                FirstSeen = now.AddHours(-seenHoursAgo),
                LastSeen = now.AddMinutes(-Random.Shared.Next(1, 40)),
            };

            foreach (var service in services)
            {
                device.AddService(service);
            }

            devices.Add(device);
        }

        Add(GatewayIp, "50:c7:bf:4e:21:8c", "TP-Link Technologies", "tplink-4f21", "mdns", "Router", "arp", 23, "_upnp._tcp");
        Add("192.168.1.17", "5c:0a:5b:3d:77:12", "Samsung Electronics", "Samsung-QN90B-8C7", "mdns", "Smart TV / display", "mdns", 21, "_upnp._tcp");
        Add("192.168.1.23", "a6:9f:3c:5b:21:7d", string.Empty, "Saras-iPhone", "mdns", "Phone", "mdns", 14);
        Add("192.168.1.31", "f0:18:98:4a:63:1f", "Apple, Inc.", "macbook-air", "mdns", "Apple device", "mdns", 18);
        Add(SelfIp, "a4:17:31:5e:2c:9b", "Dell Inc.", "DESKTOP-K7Q2M9", "llmnr", "This PC", "self", 23, "_smb._tcp");
        Add("192.168.1.58", "24:6f:28:7d:03:aa", "Espressif Inc.", "livingroom-bulb", "mdns", string.Empty, "mdns", 9, "_http._tcp");
        Add("192.168.1.64", "dc:a6:32:4b:9e:12", "Raspberry Pi Foundation", "pi-hole", "mdns", "Raspberry Pi", "mdns", 22);
        Add("192.168.1.77", "3c:d9:2b:66:10:2f", "HP Inc.", "HP-LaserJet-M104w", "ssdp", "Printer", "ssdp", 20, "_ipp._tcp");
        Add("192.168.1.88", "f4:f5:d8:22:9a:61", "Google, Inc.", "chromecast-living", "mdns", "Smart TV / display", "mdns", 16, "_googlecast._tcp");
        Add("192.168.1.96", "00:11:32:7c:5d:04", "Synology Inc.", "nas-studio", "mdns", "NAS", "mdns", 22, "_smb._tcp");

        return devices;
    }

    // -------------------------------------------------------------- latency ---

    /// <summary>
    /// Latency summary for the fictional LAN (private targets) or the internet
    /// (anything else), so the dashboard ping and the speed-test ping differ
    /// the way they would on a real network.
    /// </summary>
    public static PingStats Ping(string host, int count)
    {
        var sent = Math.Max(1, count);
        var lan = host.StartsWith("192.168.", StringComparison.Ordinal)
                  || host.StartsWith("10.", StringComparison.Ordinal)
                  || host.StartsWith("172.", StringComparison.Ordinal);
        return lan
            ? new PingStats(host, sent, sent, AvgMs: 2.4, MinMs: 1.8, MaxMs: 4.1, JitterMs: 0.5, LossPercent: 0)
            : new PingStats(host, sent, sent, AvgMs: 9.8, MinMs: 8.6, MaxMs: 12.4, JitterMs: 1.3, LossPercent: 0);
    }

    // ------------------------------------------------------------ processes ---

    private static readonly IReadOnlyList<ProcessNetworkInfo> ProcessList =
    [
        new(7412, "msedge", 24, ["203.0.113.17:443", "198.51.100.62:443", "192.0.2.10:443"]),
        new(15320, "Code", 16, ["203.0.113.8:443", "198.51.100.24:443"]),
        new(9876, "ms-teams", 11, ["192.0.2.55:443", "203.0.113.90:443"]),
        new(22044, "Spotify", 8, ["198.51.100.14:443"]),
        new(4168, "steam", 5, ["203.0.113.44:27015"]),
        new(18992, "LANMirror", 2, ["1.1.1.1:443", "198.51.100.23:443"]),
    ];

    /// <summary>Processes ranked by active connections, documentation-range remotes only.</summary>
    public static IReadOnlyList<ProcessNetworkInfo> Processes(int limit)
        => ProcessList.Take(Math.Max(1, limit)).ToList();

    // ---------------------------------------------------------- speed test ---

    /// <summary>Canned speed-test result: a plausible home broadband line.</summary>
    public static SpeedTestResult SpeedResult { get; } = new(
        DownMbps: 486.2, UpMbps: 41.3, PingMs: 9.8, JitterMs: 1.3, LossPercent: 0)
    {
        DownProvider = SpeedProvider.Cloudflare,
        UpProvider = SpeedProvider.Cloudflare,
    };

    /// <summary>
    /// Walks the UI through a short fake run (progress reports included), then
    /// returns the canned result - no bytes are ever transferred.
    /// </summary>
    public static async Task<SpeedTestResult> SimulateSpeedAsync(
        IProgress<SpeedProgress>? progress, CancellationToken ct)
    {
        progress?.Report(new SpeedProgress("download", 312.4, 11_500_000));
        await Task.Delay(400, ct).ConfigureAwait(false);
        progress?.Report(new SpeedProgress("download", 486.2, 25_000_000));
        await Task.Delay(350, ct).ConfigureAwait(false);
        progress?.Report(new SpeedProgress("upload", 41.3, 12_000_000));
        await Task.Delay(300, ct).ConfigureAwait(false);
        progress?.Report(new SpeedProgress("upload", 41.3, 25_000_000));
        await Task.Delay(200, ct).ConfigureAwait(false);
        return SpeedResult;
    }

    // ------------------------------------------------------- live counters ---

    private static readonly object Gate = new();
    private static long _rxBytes = 8_589_934_592;
    private static long _txBytes = 1_073_741_824;

    /// <summary>
    /// Cumulative interface counters that keep growing like an active
    /// connection; the dashboard's RateMeter turns them into per-second rates.
    /// </summary>
    public static (long Rx, long Tx) NextCounters()
    {
        lock (Gate)
        {
            _rxBytes += Random.Shared.Next(60_000, 1_800_000);
            _txBytes += Random.Shared.Next(8_000, 160_000);
            return (_rxBytes, _txBytes);
        }
    }

    private static readonly string[] SniffIps =
    [
        GatewayIp,
        "192.168.1.17",
        "192.168.1.23",
        "192.168.1.31",
        "192.168.1.58",
        "192.168.1.64",
        "192.168.1.77",
        "192.168.1.88",
        "192.168.1.96",
    ];

    private static readonly Dictionary<string, (long Packets, long Bytes)> SniffCounts =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Observed-traffic counters that grow while the sniffing toggle is on.</summary>
    public static IReadOnlyDictionary<string, (long Packets, long Bytes)> NextSniffSnapshot()
    {
        lock (Gate)
        {
            foreach (var ip in SniffIps)
            {
                (long Packets, long Bytes) current =
                    SniffCounts.TryGetValue(ip, out var value) ? value : (0L, 0L);
                SniffCounts[ip] = (
                    current.Packets + Random.Shared.Next(1, 7),
                    current.Bytes + Random.Shared.Next(400, 16_000));
            }

            return new Dictionary<string, (long Packets, long Bytes)>(
                SniffCounts, StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>Restarts the observed counters when sniffing starts.</summary>
    public static void ResetSniff()
    {
        lock (Gate)
        {
            SniffCounts.Clear();
        }
    }

    // -------------------------------------------------------------- seeding ---

    /// <summary>Fills a fresh (in-memory) store with fictional history for the last 24 hours.</summary>
    public static void Seed(NetMonitorStore store)
    {
        var nowEpoch = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        // Inventory plus the "online" event raised when each device was first seen.
        foreach (var device in NewDevices())
        {
            store.UpsertDevice(device);
            var firstSeen = new DateTimeOffset(device.FirstSeen).ToUnixTimeSeconds();
            store.AddEvent(device.Ip, "online", device.Hostname, firstSeen);
        }

        // Two devices left and came back, the way a real LAN does.
        store.AddEvent("192.168.1.23", "offline", "unseen after scan", nowEpoch - 6 * 3600);
        store.AddEvent("192.168.1.23", "online", "Saras-iPhone", nowEpoch - 5 * 3600);
        store.AddEvent("192.168.1.88", "offline", "unseen after scan", nowEpoch - 11 * 3600);
        store.AddEvent("192.168.1.88", "online", "chromecast-living", nowEpoch - 10 * 3600);

        // One traffic sample every 10 minutes across the last day, busier in the
        // evening and morning the way home broadband is.
        for (var minutes = 24 * 60; minutes >= 0; minutes -= 10)
        {
            var ts = nowEpoch - minutes * 60;
            var hour = DateTimeOffset.FromUnixTimeSeconds(ts).LocalDateTime.Hour;
            var scale = hour >= 17 || hour <= 9 ? 3L : 1L;
            store.AddTraffic(
                "Wi-Fi",
                sentDelta: Random.Shared.Next(40_000, 600_000) * scale,
                recvDelta: Random.Shared.Next(150_000, 4_500_000) * scale,
                tsEpoch: ts);
        }

        // Observed-activity totals for every remote device (this PC never observes itself).
        foreach (var (ip, packets, bytes) in new (string, long, long)[]
        {
            (GatewayIp, 18_400, 9_200_000),
            ("192.168.1.17", 12_600, 54_300_000),
            ("192.168.1.23", 4_100, 6_800_000),
            ("192.168.1.31", 7_900, 21_400_000),
            ("192.168.1.58", 2_300, 3_100_000),
            ("192.168.1.64", 5_600, 12_900_000),
            ("192.168.1.77", 1_800, 4_500_000),
            ("192.168.1.88", 9_400, 38_700_000),
            ("192.168.1.96", 3_200, 8_600_000),
        })
        {
            store.AddActivity(ip, packets, bytes, nowEpoch - Random.Shared.Next(600, 82_000));
        }

        // Speed tests (and their matching events), most recent first below.
        foreach (var (hoursAgo, down, up, ping, jitter) in new (double, double, double, double, double)[]
        {
            (21.5, 412.7, 38.4, 11.2, 1.8),
            (14.0, 468.1, 40.9, 9.9, 1.1),
            (6.5, 441.5, 39.6, 10.6, 1.5),
            (1.2, 486.2, 41.3, 9.8, 1.3),
        })
        {
            var ts = nowEpoch - (long)(hoursAgo * 3600);
            store.AddSpeedTest(new SpeedTestRecord(ts, down, up, ping, jitter, 0));
            store.AddEvent(
                string.Empty,
                "speedtest",
                $"down {down:0.#} Mbps, up {up:0.#} Mbps, ping {ping:0} ms",
                ts);
        }
    }
}
