using NetMonitor.Core.Connectivity;
using NetMonitor.Core.Discovery;
using NetMonitor.Core.Monitoring;
using NetMonitor.Core.Naming;
using NetMonitor.Core.Sniffing;
using NetMonitor.Core.Storage;

namespace NetMonitor.Core.Tests;

public class StorageAndLiveTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "netmon-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private string DbPath => Path.Combine(_dir, "test.db");

    private static Device SampleDevice() => new()
    {
        Ip = "192.168.1.20",
        Mac = "aa:bb:cc:dd:ee:ff",
        Vendor = "ACME",
        Hostname = "DESKTOP-1",
        NameSource = "llmnr",
        Kind = "Windows PC",
        FirstSeen = DateTime.UtcNow.AddHours(-2),
        LastSeen = DateTime.UtcNow,
    };

    // --------------------------------------------------------------- storage ---

    [Fact]
    public void Store_upserts_and_never_blanks_known_fields()
    {
        using var store = new NetMonitorStore(DbPath);
        var device = SampleDevice();
        store.UpsertDevice(device);

        // A later sighting with no hostname must not erase the known one.
        var sparse = new Device { Ip = "192.168.1.20", LastSeen = DateTime.UtcNow.AddMinutes(5) };
        store.UpsertDevice(sparse);

        var rows = store.GetDevices();
        var row = Assert.Single(rows);
        Assert.Equal("DESKTOP-1", row.Hostname);
        Assert.Equal("ACME", row.Vendor);
        Assert.Contains("192.168.1.20", store.KnownIps());
    }

    [Fact]
    public void History_row_with_private_mac_has_no_vendor_but_says_private_mac()
    {
        using var store = new NetMonitorStore(DbPath);
        store.UpsertDevice(new Device
        {
            Ip = "192.168.1.50",
            Mac = "8a:9c:32:92:47:a2",
            LastSeen = DateTime.UtcNow,
        });

        var row = Assert.Single(store.GetDevices());
        Assert.Equal(string.Empty, row.Vendor);
        Assert.Equal("Private MAC", row.VendorLabel);

        // A vendor persisted from an earlier MAC at this IP must not hide the note.
        store.UpsertDevice(new Device
        {
            Ip = "192.168.1.51",
            Mac = "36:39:b7:f0:c5:4d",
            Vendor = "ACME",
            LastSeen = DateTime.UtcNow,
        });
        Assert.Equal("Private MAC", store.GetDevices().Single(d => d.Ip == "192.168.1.51").VendorLabel);
    }

    [Fact]
    public void Store_records_events_traffic_activity_and_speed()
    {
        using var store = new NetMonitorStore(DbPath);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        store.AddEvent("192.168.1.20", "online", "llmnr", now);
        store.AddTraffic("Wi-Fi", sentDelta: 1000, recvDelta: 5000, tsEpoch: now);
        store.AddTraffic("Wi-Fi", sentDelta: 2000, recvDelta: 6000, tsEpoch: now + 10);
        store.AddActivity("192.168.1.20", packets: 3, bytes: 300, tsEpoch: now);
        store.AddActivity("192.168.1.20", packets: 2, bytes: 200, tsEpoch: now + 5);
        store.AddSpeedTest(new SpeedTestRecord(now, 42.5, 10.25, 12, 1.5, 0));

        Assert.Equal("online", Assert.Single(store.GetEvents()).Event);
        Assert.Equal(2, store.GetTraffic().Count);
        var total = Assert.Single(store.GetActivityTotals());
        Assert.Equal(5, total.Packets);
        Assert.Equal(500, total.Bytes);
        Assert.Equal(42.5, Assert.Single(store.GetSpeedTests()).DownMbps);
    }

    [Fact]
    public void Store_exports_csv_per_table_and_prunes_old_rows()
    {
        using var store = new NetMonitorStore(DbPath);
        store.UpsertDevice(SampleDevice());
        store.AddEvent("192.168.1.20", "online", "a,b", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var old = DateTimeOffset.UtcNow.AddDays(-40).ToUnixTimeSeconds();
        store.AddEvent("192.168.1.99", "offline", "stale", old);

        var written = store.ExportCsv(_dir);
        Assert.Contains(written, p => p.EndsWith("devices.csv"));
        Assert.Contains(written, p => p.EndsWith("events.csv"));
        Assert.Contains("\"a,b\"", File.ReadAllText(written.First(p => p.EndsWith("events.csv"))));

        store.PruneOlderThan(TimeSpan.FromDays(30));
        Assert.All(store.GetEvents(), e => Assert.NotEqual("offline", e.Event));
    }

    [Fact]
    public void Settings_round_trip_and_tolerate_corruption()
    {
        var path = Path.Combine(_dir, "settings.json");
        Directory.CreateDirectory(_dir);
        var settings = new AppSettings { AutoScanOnOpen = false, RetentionDays = 7, SpeedTestDownloadMb = 10 };
        settings.Save(path);

        var loaded = AppSettings.Load(path);
        Assert.False(loaded.AutoScanOnOpen);
        Assert.Equal(7, loaded.RetentionDays);
        Assert.Equal(10, loaded.SpeedTestDownloadMb);

        File.WriteAllText(path, "{not json");
        Assert.True(AppSettings.Load(path).AutoScanOnOpen); // defaults, no throw
    }

    // ------------------------------------------------------------- speed math ---

    [Theory]
    [InlineData(1_000_000, 1, 8)]            // 1 MB in 1 s = 8 Mbps
    [InlineData(12_500_000, 1, 100)]
    [InlineData(0, 5, 0)]
    public void ToMbps_converts_bytes_and_elapsed(long bytes, int seconds, double expected)
        => Assert.Equal(expected, SpeedTestService.ToMbps(bytes, TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void ToMbps_is_zero_for_zero_elapsed()
        => Assert.Equal(0, SpeedTestService.ToMbps(1000, TimeSpan.Zero));

    // ------------------------------------------------------- process counting ---

    [Fact]
    public void ProcessConnections_returns_a_ranked_list_without_throwing()
    {
        var top = ProcessConnections.GetTop(limit: 5);
        Assert.NotNull(top);
        Assert.True(top.Count <= 5);
        Assert.All(top, p => Assert.True(p.ConnectionCount > 0));
        Assert.Equal(top.OrderByDescending(p => p.ConnectionCount).Select(p => p.Pid), top.Select(p => p.Pid));
    }

    [Theory]
    [InlineData(0x0100007f, "127.0.0.1")]
    [InlineData(0x0101a8c0, "192.168.1.1")]
    public void FormatIpv4_decodes_little_endian(int value, string expected)
        => Assert.Equal(expected, ProcessConnections.FormatIpv4(value));

    // ------------------------------------------------------------ sniff parser ---

    private static byte[] Frame(string src, string dst, ushort etherType = 0x0800)
    {
        var frame = new byte[14 + 20 + 8];
        frame[12] = (byte)(etherType >> 8);
        frame[13] = (byte)(etherType & 0xFF);
        frame[14] = 0x45; // IPv4, IHL 5
        WriteIp(frame, 14 + 12, src);
        WriteIp(frame, 14 + 16, dst);
        return frame;
    }

    private static void WriteIp(byte[] frame, int offset, string ip)
    {
        var parts = ip.Split('.');
        for (var i = 0; i < 4; i++) frame[offset + i] = byte.Parse(parts[i]);
    }

    [Fact]
    public void CountRemote_attributes_outgoing_traffic_to_the_remote_host()
    {
        var frame = Frame("192.168.1.15", "192.168.1.20");
        var remote = PacketSniffer.CountRemote(frame, ["192.168.1.15"], "192.168.1.0/24", out var len);
        Assert.Equal("192.168.1.20", remote);
        Assert.Equal(frame.Length, len);
    }

    [Fact]
    public void CountRemote_attributes_incoming_traffic_to_the_sender()
    {
        var frame = Frame("192.168.1.1", "192.168.1.15");
        Assert.Equal("192.168.1.1", PacketSniffer.CountRemote(frame, ["192.168.1.15"], "192.168.1.0/24", out _));
    }

    [Fact]
    public void CountRemote_ignores_multicast_broadcast_local_and_non_ip()
    {
        string[] locals = ["192.168.1.15"];
        Assert.Null(PacketSniffer.CountRemote(Frame("224.0.0.251", "192.168.1.15"), locals, "192.168.1.0/24", out _));
        Assert.Null(PacketSniffer.CountRemote(Frame("192.168.1.15", "255.255.255.255"), locals, "192.168.1.0/24", out _));
        Assert.Null(PacketSniffer.CountRemote(Frame("192.168.1.15", "192.168.1.15"), locals, "192.168.1.0/24", out _));
        Assert.Null(PacketSniffer.CountRemote(Frame("10.0.0.9", "192.168.1.15"), locals, "192.168.1.0/24", out _));
        Assert.Null(PacketSniffer.CountRemote(Frame("192.168.1.20", "192.168.1.15", etherType: 0x86DD), locals, "192.168.1.0/24", out _));
    }

    [Fact]
    public void Sniffer_reports_unavailable_cleanly_when_no_device_matches()
    {
        // The probe must never throw, whatever Npcap state the machine is in.
        var ok = PacketSniffer.TryProbe("192.0.2.123", out var description, out var error);
        if (!ok)
        {
            Assert.False(string.IsNullOrEmpty(error));
        }
        else
        {
            Assert.False(string.IsNullOrEmpty(description));
        }
    }

    // -------------------------------------------------------------- DNS packet ---

    [Theory]
    [InlineData("192.168.101.19", "19.101.168.192.in-addr.arpa")]
    [InlineData("10.0.0.1", "1.0.0.10.in-addr.arpa")]
    public void ReverseName_round_trips(string ip, string name)
    {
        Assert.Equal(name, DnsPacket.ReverseName(ip));
        Assert.Equal(ip, DnsPacket.IpFromReverseName(name));
    }

    [Theory]
    [InlineData("MOTOG04S.local.", "MOTOG04S")]
    [InlineData("desktop-abc.", "desktop-abc")]
    [InlineData("19.101.168.192.in-addr.arpa", "")]
    [InlineData("", "")]
    public void CleanName_normalises_discovered_names(string input, string expected)
        => Assert.Equal(expected, DnsPacket.CleanName(input));
}
